using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.VirtualPro1;

namespace Gamepadly.Desktop.Core.Transport;

/// <summary>
/// Connects a physical Switch 2 Pro transport to a VirtualSwitchPro1Device:
/// forwards input states forward, and translates Switch Pro 1 HD Rumble & player LEDs backward.
/// </summary>
public sealed class Switch2ToPro1Pipeline : IAsyncDisposable
{
    private readonly IPro2Transport? _transport;
    private readonly VirtualSwitchPro1Device _virtualDevice;
    private readonly Switch1ToPro2RumbleTranslator _rumbleTranslator = new();
    private readonly Action<string> _log;
    private readonly CancellationTokenSource _cts = new();

    private volatile ControllerState _latestState = ControllerState.Neutral();
    private int _packedBackButtonMapping;
    private long _forwardedFrames;
    private long _translatedRumbles;

    public ControllerState LatestState => _latestState;
    public BackButtonMapping BackButtonMapping => BackButtonMapping.Unpack(Volatile.Read(ref _packedBackButtonMapping));
    public long ForwardedFrames => Volatile.Read(ref _forwardedFrames);
    public long TranslatedRumbles => Volatile.Read(ref _translatedRumbles);
    public VirtualSwitchPro1Device VirtualDevice => _virtualDevice;
    public IPro2Transport? Transport => _transport;

    public Switch2ToPro1Pipeline(
        IPro2Transport? transport,
        VirtualSwitchPro1Device virtualDevice,
        Action<string>? log = null,
        BackButtonMapping? initialBackButtonMapping = null)
    {
        _transport = transport;
        _virtualDevice = virtualDevice;
        _log = log ?? (_ => { });
        _packedBackButtonMapping = (initialBackButtonMapping ?? BackButtonMapping.None).Pack();

        if (_transport is not null)
        {
            _transport.StateReceived += OnPhysicalStateReceived;
        }

        _virtualDevice.RumbleReceived += OnVirtualRumbleReceived;
        _virtualDevice.PlayerLedChanged += OnVirtualPlayerLedChanged;
        _virtualDevice.HostAttachmentChanged += OnHostAttachmentChanged;
    }

    /// <summary>
    /// Updates GL / GR back-button remapping live without reconnecting.
    /// Re-evaluates the latest physical input immediately so held back buttons reflect changes right away.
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

    private void OnPhysicalStateReceived(ControllerState state)
    {
        _latestState = state;
        Interlocked.Increment(ref _forwardedFrames);
        _virtualDevice.UpdateInputState(ApplyBackButtonMapping(state, BackButtonMapping));
    }

    private static ControllerState ApplyBackButtonMapping(ControllerState state, BackButtonMapping mapping)
    {
        if (!mapping.IsActive)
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

    private void OnVirtualRumbleReceived(ReadOnlyMemory<byte> pro1Rumble8)
    {
        if (_transport is null || !_transport.IsConnected)
        {
            return;
        }

        if (!_rumbleTranslator.TryTranslate(pro1Rumble8.Span, out byte[] raw02, out bool isActive))
        {
            return;
        }

        Interlocked.Increment(ref _translatedRumbles);
        _ = SendRumbleSafeAsync(raw02, isActive);
    }

    private void OnVirtualPlayerLedChanged(byte ledMask)
    {
        if (_transport is null || !_transport.IsConnected)
        {
            return;
        }

        _ = SendLedSafeAsync(ledMask);
    }

    private void OnHostAttachmentChanged(bool attached)
    {
        _rumbleTranslator.Reset();
        if (!attached && _transport is not null && _transport.IsConnected)
        {
            _ = SendNeutralSafeAsync();
        }
    }

    private async Task SendRumbleSafeAsync(byte[] raw02, bool isActive)
    {
        if (_transport is null) return;
        try
        {
            await _transport.SendRumbleAsync(raw02, isActive, _cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _log($"[BRIDGE] Rumble send error: {ex.Message}");
        }
    }

    private async Task SendNeutralSafeAsync()
    {
        if (_transport is null) return;
        try
        {
            await _transport.SendNeutralRumbleAsync(_cts.Token).ConfigureAwait(false);
        }
        catch { /* best effort */ }
    }

    private async Task SendLedSafeAsync(byte ledMask)
    {
        if (_transport is null) return;
        try
        {
            await _transport.SetPlayerLedAsync(ledMask, _cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _log($"[BRIDGE] Player LED sync error: {ex.Message}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_transport is not null)
        {
            _transport.StateReceived -= OnPhysicalStateReceived;
        }
        _virtualDevice.RumbleReceived -= OnVirtualRumbleReceived;
        _virtualDevice.PlayerLedChanged -= OnVirtualPlayerLedChanged;
        _virtualDevice.HostAttachmentChanged -= OnHostAttachmentChanged;

        if (_transport is not null && _transport.IsConnected)
        {
            try
            {
                using var stopCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(800));
                await _transport.SendNeutralRumbleAsync(stopCts.Token).ConfigureAwait(false);
            }
            catch { /* best effort */ }
        }

        _cts.Cancel();
        _cts.Dispose();
    }
}
