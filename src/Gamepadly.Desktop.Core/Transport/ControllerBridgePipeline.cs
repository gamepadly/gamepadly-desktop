using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.Usbip;

namespace Gamepadly.Desktop.Core.Transport;

/// <summary>
/// Generalized bridge pipeline connecting any physical <see cref="IControllerTransport"/>
/// (Switch 2 Pro, Switch 1 Pro, etc.) to any virtual <see cref="IVirtualControllerDevice"/>
/// over USB/IP.
/// Serializes outgoing rumble &amp; LED commands on a single worker loop (preserving explicit stop packets)
/// so active rumble can never reorder past neutral stop packets or race disposal.
/// </summary>
public sealed class ControllerBridgePipeline : IAsyncDisposable
{
    private readonly IControllerTransport? _transport;
    private readonly IVirtualControllerDevice _virtualDevice;
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _workerCts = new();
    private readonly SemaphoreSlim _outputSignal = new(0, 1);
    private readonly object _outputGate = new();
    private readonly Task? _outputWorkerTask;

    private volatile ControllerState _latestState = ControllerState.Neutral();
    private int _packedBackButtonMapping;
    private int _faceButtonLayout;
    private long _forwardedFrames;
    private long _translatedRumbles;

    private bool _hasPendingRumble;
    private RumbleCommand _pendingRumble;
    private bool _pendingRumbleIsStop;
    private bool _hasPendingLed;
    private byte _pendingLedMask;
    private bool _disposed;

    public ControllerState LatestState => _latestState;
    public BackButtonMapping BackButtonMapping => BackButtonMapping.Unpack(Volatile.Read(ref _packedBackButtonMapping));
    public FaceButtonLayout FaceButtonLayout => (FaceButtonLayout)Volatile.Read(ref _faceButtonLayout);
    public long ForwardedFrames => Volatile.Read(ref _forwardedFrames);
    public long TranslatedRumbles => Volatile.Read(ref _translatedRumbles);
    public IVirtualControllerDevice VirtualDevice => _virtualDevice;
    public IControllerTransport? Transport => _transport;

    public ControllerBridgePipeline(
        IControllerTransport? transport,
        IVirtualControllerDevice virtualDevice,
        Action<string>? log = null,
        BackButtonMapping? initialBackButtonMapping = null,
        FaceButtonLayout initialFaceButtonLayout = FaceButtonLayout.PositionalXbox)
    {
        _transport = transport;
        _virtualDevice = virtualDevice;
        _log = log ?? (_ => { });
        _packedBackButtonMapping = (initialBackButtonMapping ?? BackButtonMapping.None).Pack();
        FaceButtonLayout cleanLayout = ControllerProfileParser.SanitizeFaceButtonLayout(initialFaceButtonLayout);
        _faceButtonLayout = (int)cleanLayout;

        if (_virtualDevice is IFaceButtonLayoutConfigurable layoutDevice)
        {
            layoutDevice.FaceButtonLayout = cleanLayout;
        }

        if (_transport is not null)
        {
            _transport.StateReceived += OnPhysicalStateReceived;
            _outputWorkerTask = Task.Run(() => RunOutputWorkerAsync(_workerCts.Token));
        }

        _virtualDevice.RumbleCommandReceived += OnVirtualRumbleCommandReceived;
        _virtualDevice.PlayerLedChanged += OnVirtualPlayerLedChanged;
        _virtualDevice.HostAttachmentChanged += OnHostAttachmentChanged;
    }

    /// <summary>
    /// Updates Switch 2 Pro GL, GR and C mappings live without reconnecting.
    /// </summary>
    public void SetBackButtonMapping(BackButtonMapping mapping)
    {
        BackButtonMapping clean = mapping.Sanitize();
        Volatile.Write(ref _packedBackButtonMapping, clean.Pack());

        if (Volatile.Read(ref _forwardedFrames) > 0)
        {
            _virtualDevice.UpdateInputState(ApplyBackButtonMapping(_latestState, clean));
        }
    }

    /// <summary>
    /// Updates ABXY face-button layout live (for Xbox 360 output) without reconnecting.
    /// </summary>
    public void SetFaceButtonLayout(FaceButtonLayout layout)
    {
        FaceButtonLayout clean = ControllerProfileParser.SanitizeFaceButtonLayout(layout);
        Volatile.Write(ref _faceButtonLayout, (int)clean);

        if (_virtualDevice is IFaceButtonLayoutConfigurable layoutDevice)
        {
            layoutDevice.FaceButtonLayout = clean;
            if (Volatile.Read(ref _forwardedFrames) > 0)
            {
                _virtualDevice.UpdateInputState(ApplyBackButtonMapping(_latestState, BackButtonMapping));
            }
        }
    }

    private void OnPhysicalStateReceived(ControllerState state)
    {
        _latestState = state;
        Interlocked.Increment(ref _forwardedFrames);
        _virtualDevice.UpdateInputState(ApplyBackButtonMapping(state, BackButtonMapping));
    }

    private ControllerState ApplyBackButtonMapping(ControllerState state, BackButtonMapping mapping)
    {
        if (_virtualDevice.OutputProfile == VirtualOutputProfile.Switch2Pro ||
            !mapping.IsActive || (_transport is not null && !_transport.Capabilities.HasBackButtons))
        {
            return state;
        }

        ControllerButtons mapped = mapping.Apply(state.Buttons);
        if (mapped == state.Buttons)
        {
            return state;
        }

        ControllerState copy = state.Clone();
        copy.Buttons = mapped;
        return copy;
    }

    private void OnVirtualRumbleCommandReceived(RumbleCommand command)
    {
        if (_transport is null || !_transport.IsConnected || Volatile.Read(ref _disposed))
        {
            return;
        }

        Interlocked.Increment(ref _translatedRumbles);
        EnqueueRumble(command);
    }

    private void OnVirtualPlayerLedChanged(byte ledMask)
    {
        if (_transport is null || !_transport.IsConnected || Volatile.Read(ref _disposed))
        {
            return;
        }

        lock (_outputGate)
        {
            _pendingLedMask = ledMask;
            _hasPendingLed = true;
        }
        SignalOutputWorker();
    }

    private void OnHostAttachmentChanged(bool attached)
    {
        _transport?.ResetRumbleState();
        if (!attached && _transport is not null && _transport.IsConnected && !Volatile.Read(ref _disposed))
        {
            EnqueueRumble(RumbleCommand.Neutral);
        }
    }

    private void EnqueueRumble(RumbleCommand command)
    {
        bool isActive = command.IsActive;
        lock (_outputGate)
        {
            // Never let a coalesced stale packet overwrite an explicit stop unless a new active rumble arrives.
            if (!_hasPendingRumble || !_pendingRumbleIsStop || isActive)
            {
                _pendingRumble = command;
                _hasPendingRumble = true;
                _pendingRumbleIsStop = !isActive;
            }
        }
        SignalOutputWorker();
    }

    private void SignalOutputWorker()
    {
        if (Volatile.Read(ref _disposed)) return;
        try
        {
            if (_outputSignal.CurrentCount == 0)
            {
                _outputSignal.Release();
            }
        }
        catch (SemaphoreFullException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task RunOutputWorkerAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _outputSignal.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            while (!ct.IsCancellationRequested)
            {
                bool sendRumble = false;
                RumbleCommand rumble = default;
                bool sendLed = false;
                byte ledMask = 0;

                lock (_outputGate)
                {
                    if (_hasPendingRumble)
                    {
                        sendRumble = true;
                        rumble = _pendingRumble;
                        _hasPendingRumble = false;
                        _pendingRumbleIsStop = false;
                    }
                    if (_hasPendingLed)
                    {
                        sendLed = true;
                        ledMask = _pendingLedMask;
                        _hasPendingLed = false;
                    }
                }

                if (!sendRumble && !sendLed)
                {
                    break;
                }

                if (_transport is null || !_transport.IsConnected)
                {
                    continue;
                }

                if (sendRumble)
                {
                    try
                    {
                        if (rumble.Kind == RumbleCommandKind.Pro2RawHdRumble && _transport is IPro2Transport pro2)
                        {
                            await pro2.SendRumbleAsync(rumble.Pro2HdRumble, rumble.IsActive, ct).ConfigureAwait(false);
                        }
                        else
                        {
                            await _transport.SendRumbleAsync(rumble, ct).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        _log($"[BRIDGE] Rumble send error: {ex.Message}");
                    }
                }

                if (sendLed)
                {
                    try
                    {
                        await _transport.SetPlayerLedAsync(ledMask, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        _log($"[BRIDGE] Player LED sync error: {ex.Message}");
                    }
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Volatile.Read(ref _disposed)) return;
        Volatile.Write(ref _disposed, true);

        if (_transport is not null)
        {
            _transport.StateReceived -= OnPhysicalStateReceived;
        }
        _virtualDevice.RumbleCommandReceived -= OnVirtualRumbleCommandReceived;
        _virtualDevice.PlayerLedChanged -= OnVirtualPlayerLedChanged;
        _virtualDevice.HostAttachmentChanged -= OnHostAttachmentChanged;

        // Stop the outgoing worker FIRST so no queued active rumble can race past the final stop packet.
        _workerCts.Cancel();
        if (_outputWorkerTask is not null)
        {
            try { await _outputWorkerTask.ConfigureAwait(false); } catch { /* ignored */ }
        }

        if (_transport is not null && _transport.IsConnected)
        {
            try
            {
                using var stopCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
                await _transport.SendNeutralRumbleAsync(stopCts.Token).ConfigureAwait(false);
            }
            catch { /* best effort */ }
        }

        _workerCts.Dispose();
        _outputSignal.Dispose();
    }
}

/// <summary>
/// Implemented by virtual controller devices that support live Nintendo-to-Xbox face-button layout switching.
/// </summary>
public interface IFaceButtonLayoutConfigurable
{
    FaceButtonLayout FaceButtonLayout { get; set; }
}
