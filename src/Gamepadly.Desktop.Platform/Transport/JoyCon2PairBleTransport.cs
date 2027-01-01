using System.Diagnostics;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Core.Rumble;
using Gamepadly.Desktop.Core.Transport;
using Gamepadly.Desktop.Platform.Runtime;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Foundation;

namespace Gamepadly.Desktop.Platform.Transport;

public interface IJoyCon2Pair : IControllerTransport
{
    IControllerTransport? GetSide(JoyCon2Side side);
    JoyCon2InputRates InputRates { get; }
    event Action<string?, string?>? PairMembershipChanged;
}

/// <summary>Physical FD2 rates. Null means absent, zero means connected without a valid sample.</summary>
public readonly record struct JoyCon2InputRates(double? LeftHz, double? RightHz)
{
    internal static JoyCon2InputRates Read(IControllerTransport? left, IControllerTransport? right) =>
        new(left is { IsConnected: true } ? left.InputRateHz : null,
            right is { IsConnected: true } ? right.InputRateHz : null);

    // Keep the single-value transport contract for callers that cannot represent both sides.
    internal double AverageHz => LeftHz is > 0 && RightHz is > 0
        ? (LeftHz.Value + RightHz.Value) * 0.5
        : Math.Max(LeftHz ?? 0, RightHz ?? 0);

    public string Format(bool includeUnit = true)
    {
        static string Rate(double hz) => hz >= 1 ? $"{hz:F0}" : "-";
        string values = (LeftHz, RightHz) switch
        {
            (double l, double r) => $"L {Rate(l)}  R {Rate(r)}",
            (double l, null) => $"L {Rate(l)}",
            (null, double r) => $"R {Rate(r)}",
            _ => "-"
        };
        return includeUnit && (LeftHz >= 1 || RightHz >= 1) ? $"{values} Hz" : values;
    }
}

/// <summary>
/// Dual-BLE WinRT transport for Nintendo Switch 2 Joy-Con 2 (Left 057E:2067 + Right 057E:2066).
/// Exposes each side separately or combines them with optional single-side sideways mode,
/// independent Left/Right HD Rumble 2, background companion hot-join/reconnection,
/// and double-locked optical mouse output via pure user-mode SendInput.
/// </summary>
public sealed class JoyCon2PairBleTransport : IJoyCon2Pair
{
    private readonly JoyCon2ReportParser _leftParser;
    private readonly JoyCon2ReportParser _rightParser;
    private readonly JoyCon2PairCombiner _combiner;
    private readonly JoyCon2OpticalMouseEngine _mouseEngine;
    private readonly OpticalMouseInterpolator _leftMouseInterpolator = new();
    private readonly OpticalMouseInterpolator _rightMouseInterpolator = new();
    private readonly IMouseInjector _mouseInjector;
    private readonly Switch1ToPro2RumbleTranslator _pro1RumbleTranslator = new();
    private readonly Action<string> _log;
    private readonly object _gate = new();
    private readonly object _mouseGate = new();
    private readonly SemaphoreSlim _mousePumpSignal = new(0, 1);

    private CancellationTokenSource? _mousePumpCts;
    private Task? _mousePumpTask;
    private long _lastLeftOpticalTicks;
    private long _lastRightOpticalTicks;

    private JoyCon2SideBleLink? _leftLink;
    private JoyCon2SideBleLink? _rightLink;
    private ulong? _expectedLeftAddress;
    private ulong? _expectedRightAddress;
    private bool _preferExtendedAdvertising;
    private bool _allowCompanionHotJoin = true;

    /// <summary>Only reconnect the originally selected Bluetooth addresses. Set before connecting.</summary>
    public bool KnownCompanionsOnly { get; set; }
    private byte _lastPlayerLedMask = 0x01;
    private double _rumbleGain;
    private long _archivedRumblePacketsSent;
    private bool _isConnected;
    private bool _disposed;

    // Background watcher that hot-joins or reconnects the missing Joy-Con 2 side while one side is active.
    private BluetoothLEAdvertisementWatcher? _missingSideWatcher;
    private TypedEventHandler<BluetoothLEAdvertisementWatcher, BluetoothLEAdvertisementReceivedEventArgs>? _watcherReceivedHandler;
    private int _leftJoinBusy;
    private int _rightJoinBusy;
    private long _leftJoinCooldownUntilTicks;
    private long _rightJoinCooldownUntilTicks;
    private Task? _leftJoinTask;
    private Task? _rightJoinTask;
    private CancellationTokenSource? _sessionCts;

    public ControllerKind ControllerKind => ControllerKind.JoyCon2Pair;
    public ControllerCapabilities Capabilities => ControllerCapabilities.JoyCon2Pair;
    public string TransportName => "BLE (WinRT)";
    public bool IsConnected => Volatile.Read(ref _isConnected);

    IControllerTransport? IJoyCon2Pair.GetSide(JoyCon2Side side)
    {
        lock (_gate) return side == JoyCon2Side.Left ? _leftLink : _rightLink;
    }

    public bool LeftConnected => _combiner.LeftConnected;
    public bool RightConnected => _combiner.RightConnected;
    public string? LeftAddress { get; private set; }
    public string? RightAddress { get; private set; }
    public BatteryInfo? LeftBattery => _combiner.LeftBattery;
    public BatteryInfo? RightBattery => _combiner.RightBattery;
    public bool IsMouseActiveOnSurface => _mouseEngine.IsAnySideActiveOnSurface;
    private volatile ControllerState _currentState = ControllerState.Neutral();
    internal ControllerState CurrentState => _currentState;
    public bool IsSingleSideHorizontalActive => _combiner.IsSingleSideHorizontalActive;

    public string DeviceDescription
    {
        get
        {
            bool l = LeftConnected;
            bool r = RightConnected;
            if (l && r) return "Joy-Con 2 (L + R)";
            if (l) return string.IsNullOrEmpty(LeftAddress) ? "Joy-Con 2 (L)" : $"Joy-Con 2 (L) ({LeftAddress})";
            if (r) return string.IsNullOrEmpty(RightAddress) ? "Joy-Con 2 (R)" : $"Joy-Con 2 (R) ({RightAddress})";
            return "Joy-Con 2";
        }
    }

    public JoyCon2InputRates InputRates
    {
        get
        {
            lock (_gate) return JoyCon2InputRates.Read(_leftLink, _rightLink);
        }
    }

    public double InputRateHz => InputRates.AverageHz;

    public long RumblePacketsSent
    {
        get
        {
            JoyCon2SideBleLink? l;
            JoyCon2SideBleLink? r;
            lock (_gate)
            {
                l = _leftLink;
                r = _rightLink;
            }
            return Interlocked.Read(ref _archivedRumblePacketsSent) +
                   (l?.RumblePacketsSent ?? 0) +
                   (r?.RumblePacketsSent ?? 0);
        }
    }

    public double RumbleGain
    {
        get => Volatile.Read(ref _rumbleGain);
        set
        {
            lock (_gate)
            {
                Volatile.Write(ref _rumbleGain, double.IsFinite(value) ? Math.Clamp(value, 0.0, 2.0) : 1.0);
                if (_leftLink is not null) _leftLink.RumbleGain = _rumbleGain;
                if (_rightLink is not null) _rightLink.RumbleGain = _rumbleGain;
            }
        }
    }

    public bool OpticalMouseEnabled
    {
        get => _mouseEngine.Enabled;
        set
        {
            lock (_mouseGate)
            {
                if (Volatile.Read(ref _disposed)) return;
                bool prev = _mouseEngine.Enabled;
                _mouseEngine.Enabled = value;
                if (prev && !value)
                {
                    _leftMouseInterpolator.Reset();
                    _rightMouseInterpolator.Reset();
                    OpticalMouseOutput release = _mouseEngine.ReleaseAll();
                    _mouseInjector.Apply(release);
                    _mouseInjector.ReleaseAllButtons();
                }
            }
        }
    }

    public double OpticalMouseSensitivity
    {
        get => _mouseEngine.Sensitivity;
        set => _mouseEngine.Sensitivity = value;
    }

    /// <summary>Updates sideways button mapping when the virtual output changes.</summary>
    public void SetOutputProfile(VirtualOutputProfile profile)
    {
        lock (_mouseGate) PublishCombined(_combiner.SetOutputProfile(profile));
    }

    public bool SingleSideHorizontalMode
    {
        get => _combiner.SingleSideHorizontalMode;
        set
        {
            _combiner.SingleSideHorizontalMode = value;
            if (IsConnected)
            {
                lock (_mouseGate) PublishCombined(_combiner.GetCurrentCombinedState());
            }
        }
    }

    public event Action<ControllerState>? StateReceived;
    public event Action<string>? Disconnected;
    public event Action<string?, string?>? PairMembershipChanged;

    public JoyCon2PairBleTransport(
        double deadzonePercent = StickDeadzoneConfig.DefaultPercent,
        double rumbleGain = 1.0,
        bool opticalMouseEnabled = true,
        double opticalMouseSensitivity = JoyCon2OpticalMouseEngine.DefaultSensitivity,
        bool singleSideHorizontalMode = true,
        Action<string>? log = null,
        IMouseInjector? mouseInjector = null)
    {
        var dz = new StickDeadzoneConfig(deadzonePercent, deadzonePercent).Normalize();
        var leftNorm = new StickNormalizer(StickNormalizer.JoyCon2DefaultDirectionalRange) { Deadzones = dz };
        var rightNorm = new StickNormalizer(StickNormalizer.JoyCon2DefaultDirectionalRange) { Deadzones = dz };

        _leftParser = new JoyCon2ReportParser(JoyCon2Side.Left, leftNorm, warmupButtonFrames: 4);
        _rightParser = new JoyCon2ReportParser(JoyCon2Side.Right, rightNorm, warmupButtonFrames: 4);
        _combiner = new JoyCon2PairCombiner { SingleSideHorizontalMode = singleSideHorizontalMode };
        _mouseEngine = new JoyCon2OpticalMouseEngine
        {
            Enabled = opticalMouseEnabled,
            Sensitivity = opticalMouseSensitivity
        };
        _mouseInjector = mouseInjector ?? new Win32MouseInjector();
        _rumbleGain = double.IsFinite(rumbleGain) ? Math.Clamp(rumbleGain, 0.0, 2.0) : 1.0;
        _log = log ?? (_ => { });
    }

    public void ApplyDeadzone(double deadzonePercent)
    {
        var dz = new StickDeadzoneConfig(deadzonePercent, deadzonePercent).Normalize();
        _leftParser.StickNormalizer.Deadzones = dz;
        _rightParser.StickNormalizer.Deadzones = dz;
    }

    /// <summary>Adjust one side without changing the other player's stick.</summary>
    public void ApplyDeadzone(JoyCon2Side side, double deadzonePercent)
    {
        var parser = side == JoyCon2Side.Left ? _leftParser : _rightParser;
        parser.StickNormalizer.Deadzones = new StickDeadzoneConfig(deadzonePercent, deadzonePercent).Normalize();
    }

    internal StickDeadzoneConfig GetDeadzone(JoyCon2Side side) =>
        (side == JoyCon2Side.Left ? _leftParser : _rightParser).StickNormalizer.Deadzones;

    public void ResetStickCalibration()
    {
        _leftParser.StickNormalizer.ResetAutoCenter();
        _rightParser.StickNormalizer.ResetAutoCenter();
    }

    public void ResetGyroCalibration()
    {
        _leftParser.GyroCalibration.Reset();
        _rightParser.GyroCalibration.Reset();
    }

    /// <summary>
    /// Immediately disables optical mouse output and releases any held OS mouse buttons.
    /// Called at the start of teardown or anti-cheat auto-pause before waiting on USB/IP detach.
    /// </summary>
    public void ReleaseMouseInputImmediately()
    {
        lock (_mouseGate)
        {
            _mouseEngine.Enabled = false;
            _leftMouseInterpolator.Reset();
            _rightMouseInterpolator.Reset();
            _lastLeftOpticalTicks = 0;
            _lastRightOpticalTicks = 0;
            OpticalMouseOutput release = _mouseEngine.ReleaseAll();
            _mouseInjector.Apply(release);
            _mouseInjector.ReleaseAllButtons();
        }
    }

    public Task ConnectAsync(
        ulong? leftAddress,
        ulong? rightAddress,
        TimeSpan scanTimeout,
        CancellationToken ct,
        bool allowCompanionHotJoin = true,
        bool addressesFromFreshScan = false) =>
        ConnectAsync(leftAddress, rightAddress, scanTimeout, ct, allowCompanionHotJoin,
            addressesFromFreshScan, isRememberedFallback: false);

    internal async Task ConnectAsync(
        ulong? leftAddress, ulong? rightAddress, TimeSpan scanTimeout, CancellationToken ct,
        bool allowCompanionHotJoin, bool addressesFromFreshScan, bool isRememberedFallback)
    {
        BleAdapterStatus adapterStatus = await Pro2BleTransport.ProbeAdapterAsync(ct).ConfigureAwait(false);
        _log($"[JC2] Adapter: {adapterStatus.Summary}");
        Pro2BleTransport.EnsureAdapterReadyForScan(adapterStatus);
        _preferExtendedAdvertising = adapterStatus.ExtendedAdvertisingSupported;
        _allowCompanionHotJoin = allowCompanionHotJoin;

        ulong? resolvedLeft = leftAddress;
        ulong? resolvedRight = rightAddress;
        lock (_gate)
        {
            if (leftAddress.HasValue) _expectedLeftAddress = leftAddress.Value;
            if (rightAddress.HasValue) _expectedRightAddress = rightAddress.Value;
        }
        bool freshLeft = addressesFromFreshScan && resolvedLeft.HasValue;
        bool freshRight = addressesFromFreshScan && resolvedRight.HasValue;

        if (!resolvedLeft.HasValue && !resolvedRight.HasValue)
        {
            _log($"[JC2] Scanning for Joy-Con 2 ({scanTimeout.TotalSeconds:F0}s)... Long-press the magnetic rail sync button.");
            IReadOnlyList<BleScanCandidate> scanned = await Pro2BleTransport.ScanAsync(
                scanTimeout,
                _log,
                ct,
                stopEarlyOnExactMatch: true,
                joyCon2Only: true).ConfigureAwait(false);

            BleScanCandidate? leftCand = scanned.FirstOrDefault(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Left);
            BleScanCandidate? rightCand = scanned.FirstOrDefault(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Right);
            resolvedLeft = leftCand?.Address;
            resolvedRight = rightCand?.Address;
            freshLeft = resolvedLeft.HasValue;
            freshRight = resolvedRight.HasValue;

            if (!resolvedLeft.HasValue && !resolvedRight.HasValue)
            {
                throw new ControllerNotFoundException(new WirelessScanTarget(ControllerKind.JoyCon2Pair));
            }
        }

        lock (_gate)
        {
            _sessionCts = new CancellationTokenSource();
        }

        using var silentProbeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var attempt = new JoyCon2ConnectAttempt(scanTimeout, isRememberedFallback, ct, silentProbeCts.Token);
        var connectTasks = new List<Task<(JoyCon2Side Side, JoyCon2SideBleLink? Link, Exception? Error)>>();
        if (resolvedLeft.HasValue)
        {
            connectTasks.Add(ConnectSideInternalAsync(
                JoyCon2Side.Left,
                resolvedLeft.Value,
                waitForAd: !freshLeft,
                attempt));
        }
        if (resolvedRight.HasValue)
        {
            connectTasks.Add(ConnectSideInternalAsync(
                JoyCon2Side.Right,
                resolvedRight.Value,
                waitForAd: !freshRight,
                attempt));
        }

        // Only a silent companion is subject to the short wait. An advertised side can finish
        // its own bounded GATT handshake and retry before we attach the virtual controllers.
        int connectedCount = 0;
        Exception? firstError = null;
        if (connectTasks.Count == 2 && allowCompanionHotJoin)
        {
            Task<(JoyCon2Side Side, JoyCon2SideBleLink? Link, Exception? Error)> firstTask =
                await Task.WhenAny(connectTasks).ConfigureAwait(false);
            var firstRes = await firstTask.ConfigureAwait(false);
            var secondTask = connectTasks[0] == firstTask ? connectTasks[1] : connectTasks[0];

            if (firstRes.Link is not null)
            {
                if (AttachSideLink(firstRes.Side, firstRes.Link, requireConnectedSession: false))
                {
                    connectedCount++;
                    silentProbeCts.CancelAfter(TimeSpan.FromSeconds(3));
                }
                else
                {
                    await firstRes.Link.DisposeAsync().ConfigureAwait(false);
                }
            }
            else if (firstRes.Error is not null)
            {
                firstError ??= firstRes.Error;
                _log($"[JC2] Initial connect for {firstRes.Side} did not succeed: {firstRes.Error.Message}");
            }

            var secondRes = await secondTask.ConfigureAwait(false);
            if (secondRes.Link is not null)
            {
                if (AttachSideLink(secondRes.Side, secondRes.Link, requireConnectedSession: false))
                {
                    connectedCount++;
                }
                else
                {
                    await secondRes.Link.DisposeAsync().ConfigureAwait(false);
                }
            }
            else if (secondRes.Error is not null)
            {
                firstError ??= secondRes.Error;
                if (!ct.IsCancellationRequested)
                {
                    _log($"[JC2] Initial connect for {secondRes.Side} did not succeed: {secondRes.Error.Message}");
                }
            }
        }
        else
        {
            var results = await Task.WhenAll(connectTasks).ConfigureAwait(false);
            foreach (var (side, link, err) in results)
            {
                if (link is not null)
                {
                    if (AttachSideLink(side, link, requireConnectedSession: false))
                    {
                        connectedCount++;
                    }
                    else
                    {
                        await link.DisposeAsync().ConfigureAwait(false);
                    }
                }
                else if (err is not null)
                {
                    firstError ??= err;
                    _log($"[JC2] Initial connect for {side} did not succeed: {err.Message}");
                }
            }
        }

        // Verify at least one attached side is still live after both handshake branches finish.
        bool anyLive;
        lock (_gate)
        {
            anyLive = !_disposed &&
                      ((_leftLink is not null && _leftLink.IsConnected) ||
                       (_rightLink is not null && _rightLink.IsConnected));
            if (anyLive)
            {
                _isConnected = true;
            }
        }

        if (connectedCount == 0 || !anyLive)
        {
            ct.ThrowIfCancellationRequested();
            throw firstError ?? new TimeoutException("Failed to connect to Joy-Con 2.");
        }

        lock (_gate)
        {
            if (!_disposed && _mousePumpCts is null)
            {
                _mousePumpCts = new CancellationTokenSource();
                _mousePumpTask = Task.Run(() => RunMouseInterpolationPumpAsync(_mousePumpCts.Token));
            }
        }

        UpdateMissingSideWatcher();
        PairMembershipChanged?.Invoke(LeftAddress, RightAddress);
    }

    private async Task<(JoyCon2Side Side, JoyCon2SideBleLink? Link, Exception? Error)> ConnectSideInternalAsync(
        JoyCon2Side side,
        ulong address,
        bool waitForAd,
        JoyCon2ConnectAttempt attempt)
    {
        JoyCon2ReportParser parser = side == JoyCon2Side.Left ? _leftParser : _rightParser;
        parser.ResetSession();
        var link = new JoyCon2SideBleLink(side, parser, _log);
        try
        {
            await link.ConnectAsync(address, waitForAd, _preferExtendedAdvertising, attempt).ConfigureAwait(false);
            return (side, link, null);
        }
        catch (Exception ex)
        {
            await link.DisposeAsync().ConfigureAwait(false);
            return (side, null, ex);
        }
    }

    internal bool AttachSideLink(JoyCon2Side side, JoyCon2SideBleLink link, bool requireConnectedSession)
    {
        link.FrameReceived += OnSideFrameReceived;
        link.LinkDisconnected += OnSideDisconnected;

        lock (_gate)
        {
            if (_disposed || (requireConnectedSession && !_isConnected) || !link.IsConnected)
            {
                link.FrameReceived -= OnSideFrameReceived;
                link.LinkDisconnected -= OnSideDisconnected;
                return false;
            }

            link.RumbleGain = RumbleGain;
            if (side == JoyCon2Side.Left)
            {
                if (_leftLink is not null)
                {
                    link.FrameReceived -= OnSideFrameReceived;
                    link.LinkDisconnected -= OnSideDisconnected;
                    return false;
                }
                _leftLink = link;
                _expectedLeftAddress = link.BluetoothAddress;
                LeftAddress = link.FormattedAddress;
            }
            else
            {
                if (_rightLink is not null)
                {
                    link.FrameReceived -= OnSideFrameReceived;
                    link.LinkDisconnected -= OnSideDisconnected;
                    return false;
                }
                _rightLink = link;
                _expectedRightAddress = link.BluetoothAddress;
                RightAddress = link.FormattedAddress;
            }
        }

        _combiner.SetSideConnected(side, true);

        byte ledMask = Volatile.Read(ref _lastPlayerLedMask);
        _ = Task.Run(async () =>
        {
            try
            {
                using var ledCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));
                await link.SetPlayerLedAsync(ledMask, ledCts.Token).ConfigureAwait(false);
            }
            catch { /* non-fatal */ }
        });
        return true;
    }

    private void OnSideFrameReceived(JoyCon2SideBleLink link, JoyCon2SideFrame frame)
    {
        bool shouldSignalMousePump = false;
        lock (_mouseGate)
        {
            if (Volatile.Read(ref _disposed)) return;
            OpticalMouseOutput mouseOut = _mouseEngine.ProcessFrame(frame);
            bool sideActiveOnSurface = mouseOut.IsSideActiveOnSurface;
            OpticalMouseInterpolator sideInterp = frame.Side == JoyCon2Side.Left
                ? _leftMouseInterpolator
                : _rightMouseInterpolator;

            int immediateDx = 0;
            int immediateDy = 0;
            if (sideActiveOnSurface)
            {
                long prevTicks = frame.Side == JoyCon2Side.Left ? _lastLeftOpticalTicks : _lastRightOpticalTicks;
                if (frame.Side == JoyCon2Side.Left) _lastLeftOpticalTicks = frame.ReceivedTicks;
                else _lastRightOpticalTicks = frame.ReceivedTicks;

                double intervalMs = prevTicks > 0
                    ? Stopwatch.GetElapsedTime(prevTicks, frame.ReceivedTicks).TotalMilliseconds
                    : 15.0;

                shouldSignalMousePump = sideInterp.ProcessMouseOutput(
                    mouseOut,
                    intervalMs,
                    out int stepImmediateDx,
                    out int stepImmediateDy);
                immediateDx += stepImmediateDx;
                immediateDy += stepImmediateDy;
            }
            else
            {
                if (frame.Side == JoyCon2Side.Left) _lastLeftOpticalTicks = 0;
                else _lastRightOpticalTicks = 0;
                sideInterp.Reset();
            }

            if (immediateDx != 0 || immediateDy != 0 ||
                mouseOut.WheelDelta != 0 ||
                mouseOut.PressedButtons != OpticalMouseButtons.None ||
                mouseOut.ReleasedButtons != OpticalMouseButtons.None)
            {
                _mouseInjector.Apply(new OpticalMouseOutput(
                    DeltaX: immediateDx,
                    DeltaY: immediateDy,
                    WheelDelta: mouseOut.WheelDelta,
                    PressedButtons: mouseOut.PressedButtons,
                    ReleasedButtons: mouseOut.ReleasedButtons,
                    IsSideActiveOnSurface: sideActiveOnSurface));
            }

            // Publish in frame order so a concurrent companion report cannot restore a released button.
            link.PublishSideState(frame, sideActiveOnSurface);
            PublishCombined(_combiner.UpdateSideFrame(frame, suppressMouseActionButtons: sideActiveOnSurface));
        }

        if (shouldSignalMousePump)
        {
            SignalMousePump();
        }
    }

    private void PublishCombined(ControllerState state)
    {
        _currentState = state;
        StateReceived?.Invoke(state);
    }

    private void SignalMousePump()
    {
        if (Volatile.Read(ref _disposed)) return;
        try
        {
            if (_mousePumpSignal.CurrentCount == 0)
            {
                _mousePumpSignal.Release();
            }
        }
        catch (SemaphoreFullException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task RunMouseInterpolationPumpAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _mousePumpSignal.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }

            // Create PeriodicTimer only for the duration of an active motion burst so idle periods incur zero
            // 200Hz wakeups and resuming never fires a buffered 0ms double-tick burst.
            using var burstTimer = new PeriodicTimer(TimeSpan.FromMilliseconds(OpticalMouseInterpolator.DefaultTickMs));
            while (!ct.IsCancellationRequested)
            {
                bool hasMore;
                lock (_mouseGate)
                {
                    if (Volatile.Read(ref _disposed) || !_mouseEngine.Enabled || !_mouseEngine.IsAnySideActiveOnSurface)
                    {
                        _leftMouseInterpolator.Reset();
                        _rightMouseInterpolator.Reset();
                        break;
                    }

                    int stepDx = 0;
                    int stepDy = 0;
                    if (_leftMouseInterpolator.TryStep(out int ldx, out int ldy))
                    {
                        stepDx += ldx;
                        stepDy += ldy;
                    }
                    if (_rightMouseInterpolator.TryStep(out int rdx, out int rdy))
                    {
                        stepDx += rdx;
                        stepDy += rdy;
                    }

                    if (stepDx != 0 || stepDy != 0)
                    {
                        _mouseInjector.Apply(new OpticalMouseOutput(
                            DeltaX: stepDx,
                            DeltaY: stepDy,
                            WheelDelta: 0,
                            PressedButtons: OpticalMouseButtons.None,
                            ReleasedButtons: OpticalMouseButtons.None,
                            IsSideActiveOnSurface: true));
                    }

                    hasMore = _leftMouseInterpolator.HasPendingMotion || _rightMouseInterpolator.HasPendingMotion;
                }

                if (!hasMore)
                {
                    break;
                }

                try
                {
                    if (!await burstTimer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                    {
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private void OnSideDisconnected(JoyCon2SideBleLink dropped, string reason)
    {
        JoyCon2Side side = dropped.Side;
        bool otherSideAlive;
        bool shouldNotifyAllDisconnected = false;

        lock (_gate)
        {
            if (_disposed || (side == JoyCon2Side.Left ? _leftLink : _rightLink) != dropped) return;
            if (side == JoyCon2Side.Left) _leftLink = null;
            else _rightLink = null;

            otherSideAlive = (_leftLink is not null && _leftLink.IsConnected) ||
                             (_rightLink is not null && _rightLink.IsConnected);
            if (!otherSideAlive && _isConnected)
            {
                _isConnected = false;
                shouldNotifyAllDisconnected = true;
            }
        }

        Interlocked.Add(ref _archivedRumblePacketsSent, dropped.RumblePacketsSent);
        dropped.FrameReceived -= OnSideFrameReceived;
        dropped.LinkDisconnected -= OnSideDisconnected;
        _ = Task.Run(async () =>
        {
            try { await dropped.DisposeAsync().ConfigureAwait(false); } catch { /* ignored */ }
        });

        // Release any mouse buttons that were held by the dropped side under _mouseGate so the cursor never sticks.
        lock (_mouseGate)
        {
            if (side == JoyCon2Side.Left)
            {
                _lastLeftOpticalTicks = 0;
                _leftMouseInterpolator.Reset();
            }
            else
            {
                _lastRightOpticalTicks = 0;
                _rightMouseInterpolator.Reset();
            }
            if (shouldNotifyAllDisconnected)
            {
                _leftMouseInterpolator.Reset();
                _rightMouseInterpolator.Reset();
            }
            OpticalMouseOutput mouseRelease = _mouseEngine.ReleaseSide(side);
            if (mouseRelease.HasAnyAction)
            {
                _mouseInjector.Apply(mouseRelease);
            }
            if (shouldNotifyAllDisconnected)
            {
                _mouseInjector.ReleaseAllButtons();
            }
            PublishCombined(_combiner.SetSideConnected(side, false));
        }

        if (otherSideAlive)
        {
            _log($"[JC2] {side} side disconnected ({reason}); continuing seamlessly with remaining side and watching for reconnect...");
            UpdateMissingSideWatcher();
            PairMembershipChanged?.Invoke(
                LeftConnected ? LeftAddress : null,
                RightConnected ? RightAddress : null);
            return;
        }

        if (shouldNotifyAllDisconnected)
        {
            StopMissingSideWatcher();
            _log($"[JC2] All Joy-Con 2 links disconnected ({reason}).");
            Disconnected?.Invoke("Joy-Con 2 BLE links disconnected");
        }
    }

    private void UpdateMissingSideWatcher()
    {
        bool needWatcher;
        lock (_gate)
        {
            needWatcher = !_disposed &&
                          _isConnected &&
                          _allowCompanionHotJoin &&
                          (_leftLink is null || _rightLink is null);
        }

        if (!needWatcher)
        {
            StopMissingSideWatcher();
            return;
        }

        StartMissingSideWatcher();
    }

    private void StartMissingSideWatcher()
    {
        lock (_gate)
        {
            if (_missingSideWatcher is not null || _disposed || !_isConnected)
            {
                return;
            }

            var watcher = new BluetoothLEAdvertisementWatcher
            {
                ScanningMode = BluetoothLEScanningMode.Active
            };
            if (_preferExtendedAdvertising)
            {
                try { watcher.AllowExtendedAdvertisements = true; } catch { /* fallback to legacy */ }
            }

            TypedEventHandler<BluetoothLEAdvertisementWatcher, BluetoothLEAdvertisementReceivedEventArgs> handler =
                (_, args) => HandleMissingSideAdvertisement(args);
            watcher.Received += handler;

            try
            {
                watcher.Start();
                _missingSideWatcher = watcher;
                _watcherReceivedHandler = handler;
                _log("[JC2] Companion hot-join listener active for missing Joy-Con 2 side.");
            }
            catch (Exception ex)
            {
                watcher.Received -= handler;
                _log($"[JC2] Companion hot-join listener skipped: {ex.Message}");
            }
        }
    }

    private void StopMissingSideWatcher()
    {
        BluetoothLEAdvertisementWatcher? watcher;
        TypedEventHandler<BluetoothLEAdvertisementWatcher, BluetoothLEAdvertisementReceivedEventArgs>? handler;
        lock (_gate)
        {
            watcher = _missingSideWatcher;
            handler = _watcherReceivedHandler;
            _missingSideWatcher = null;
            _watcherReceivedHandler = null;
        }

        if (watcher is not null)
        {
            if (handler is not null)
            {
                watcher.Received -= handler;
            }
            try { watcher.Stop(); } catch { /* ignored */ }
        }
    }

    /// <summary>
    /// Decides whether a Joy-Con 2 BLE advertisement heard by the background companion hot-join watcher
    /// should trigger a connection attempt. Prefers the saved companion MAC, ignores unrelated nearby
    /// 0x81 console-wake advertisements, and requires explicit Pairing mode when replacing a known companion.
    /// </summary>
    public static bool ShouldAcceptHotJoinAdvertisement(
        ulong advertiserAddress,
        Switch2BleAdvertisementKind adKind,
        ulong? expectedCompanionAddress)
    {
        if (expectedCompanionAddress.HasValue && advertiserAddress == expectedCompanionAddress.Value)
        {
            return true;
        }

        if (adKind == Switch2BleAdvertisementKind.Wake)
        {
            return false;
        }

        if (expectedCompanionAddress.HasValue)
        {
            return adKind == Switch2BleAdvertisementKind.Pairing;
        }

        return true;
    }

    internal bool CanJoin(ulong address, Switch2BleAdvertisementKind kind, ulong? expected) =>
        KnownCompanionsOnly ? expected == address : ShouldAcceptHotJoinAdvertisement(address, kind, expected);

    private void HandleMissingSideAdvertisement(BluetoothLEAdvertisementReceivedEventArgs args)
    {
        if (Volatile.Read(ref _disposed) || !Volatile.Read(ref _isConnected)) return;

        Switch2BleDeviceKind mfgKind = Switch2BleDeviceKind.Unknown;
        Switch2BleAdvertisementKind advKind = Switch2BleAdvertisementKind.Unknown;
        foreach (BluetoothLEManufacturerData m in args.Advertisement.ManufacturerData)
        {
            if (m.CompanyId != Pro2ProtocolConstants.NintendoBleCompanyId) continue;
            try
            {
                byte[] payload = Pro2BleTransport.ReadIBuffer(m.Data);
                Switch2BleDeviceKind parsed = Pro2ProtocolConstants.IdentifyManufacturerSignature(payload);
                if (Pro2ProtocolConstants.IsJoyCon2(parsed))
                {
                    mfgKind = parsed;
                    advKind = Pro2ProtocolConstants.IdentifyAdvertisementKind(payload);
                    break;
                }
            }
            catch { /* ignore malformed mfg buffer */ }
        }

        if (!Pro2ProtocolConstants.IsJoyCon2(mfgKind)) return;

        JoyCon2Side side = mfgKind == Switch2BleDeviceKind.JoyCon2Left ? JoyCon2Side.Left : JoyCon2Side.Right;
        ulong addr = args.BluetoothAddress;
        long now = Stopwatch.GetTimestamp();

        CancellationToken sessionCt;
        lock (_gate)
        {
            if (_disposed || !_isConnected || _sessionCts is null) return;
            ulong? expectedAddr = side == JoyCon2Side.Left ? _expectedLeftAddress : _expectedRightAddress;
            if (!CanJoin(addr, advKind, expectedAddr))
            {
                return;
            }
            if (side == JoyCon2Side.Left)
            {
                if (_leftLink is not null || now < _leftJoinCooldownUntilTicks || _leftJoinBusy != 0) return;
                _leftJoinBusy = 1;
            }
            else
            {
                if (_rightLink is not null || now < _rightJoinCooldownUntilTicks || _rightJoinBusy != 0) return;
                _rightJoinBusy = 1;
            }

            sessionCt = _sessionCts.Token;
            Task joinTask = Task.Run(() => HotJoinSideAsync(side, addr, sessionCt));
            if (side == JoyCon2Side.Left) _leftJoinTask = joinTask;
            else _rightJoinTask = joinTask;
        }
    }

    private async Task HotJoinSideAsync(JoyCon2Side side, ulong address, CancellationToken ct)
    {
        try
        {
            if (Volatile.Read(ref _disposed) || ct.IsCancellationRequested) return;

            _log($"[JC2] Hot-joining {side} Joy-Con 2 ({Pro2BleTransport.FormatBluetoothAddress(address)})...");
            var (_, link, err) = await ConnectSideInternalAsync(
                side,
                address,
                waitForAd: false,
                new JoyCon2ConnectAttempt(TimeSpan.FromSeconds(10), false, ct, ct)).ConfigureAwait(false);

            if (link is null)
            {
                if (err is not null && !ct.IsCancellationRequested)
                {
                    _log($"[JC2] Hot-join {side} failed ({err.Message}); will retry on next advertisement.");
                }
                long cooldownUntil = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 3L;
                lock (_gate)
                {
                    if (side == JoyCon2Side.Left) _leftJoinCooldownUntilTicks = cooldownUntil;
                    else _rightJoinCooldownUntilTicks = cooldownUntil;
                }
                return;
            }

            if (!AttachSideLink(side, link, requireConnectedSession: true))
            {
                await link.DisposeAsync().ConfigureAwait(false);
                return;
            }

            UpdateMissingSideWatcher();
            PairMembershipChanged?.Invoke(
                LeftConnected ? LeftAddress : null,
                RightConnected ? RightAddress : null);
            _log($"[JC2] Hot-joined {side} Joy-Con 2 cleanly; active mode = {DeviceDescription}.");
        }
        catch { /* non-fatal hot-join error */ }
        finally
        {
            lock (_gate)
            {
                if (side == JoyCon2Side.Left) _leftJoinBusy = 0;
                else _rightJoinBusy = 0;
            }
        }
    }

    public void ResetRumbleState()
    {
        lock (_gate)
        {
            _pro1RumbleTranslator.Reset();
        }
    }

    public ValueTask SendRumbleAsync(RumbleCommand command, CancellationToken cancellationToken)
    {
        if (!IsConnected || Volatile.Read(ref _disposed)) return ValueTask.CompletedTask;

        JoyCon2SideBleLink? left;
        JoyCon2SideBleLink? right;
        lock (_gate)
        {
            left = _leftLink;
            right = _rightLink;
        }

        double gain = RumbleGain;

        switch (command.Kind)
        {
            case RumbleCommandKind.Neutral:
                left?.EnqueueNeutralRumble();
                right?.EnqueueNeutralRumble();
                return ValueTask.CompletedTask;

            case RumbleCommandKind.DualMotor:
                byte large = command.LargeMotor;
                byte small = command.SmallMotor;
                // When only one Joy-Con 2 is connected, blend both motors so single-side players
                // still feel high-frequency (right motor) or heavy (left motor) cues cleanly.
                if ((left is not null) ^ (right is not null))
                {
                    byte blended = Math.Max(large, small);
                    large = blended;
                    small = blended;
                }

                if (XboxRumbleToHdRumbleSynthesizer.TryEncodeToPro2Raw02(
                        large,
                        small,
                        out byte[] dualRaw02,
                        out _))
                {
                    left?.EnqueueRaw02Rumble(dualRaw02, gain);
                    right?.EnqueueRaw02Rumble(dualRaw02, gain);
                }
                return ValueTask.CompletedTask;

            case RumbleCommandKind.Pro2RawHdRumble:
                EnqueueHdRumble(command.Pro2HdRumble.Span);
                return ValueTask.CompletedTask;

            case RumbleCommandKind.Pro1RawHdRumble:
                byte[] pro1Raw02;
                lock (_gate)
                {
                    if (!_pro1RumbleTranslator.TryTranslate(command.Pro1HdRumble8.Span, out pro1Raw02, out _))
                    {
                        return ValueTask.CompletedTask;
                    }
                }

                EnqueueHdRumble(pro1Raw02);
                return ValueTask.CompletedTask;

            default:
                return ValueTask.CompletedTask;
        }

        void EnqueueHdRumble(ReadOnlySpan<byte> packet)
        {
            // With one side connected, retain a cue addressed only to its missing companion.
            bool? sourceRight = null;
            if ((left is null) != (right is null))
            {
                bool l = Pro2RumbleEncoder.HasActiveEffectInBlock(packet.Slice(1, Pro2RumbleEncoder.SingleSideBlockSize));
                bool r = Pro2RumbleEncoder.HasActiveEffectInBlock(packet.Slice(17, Pro2RumbleEncoder.SingleSideBlockSize));
                if (l != r) sourceRight = r;
            }
            left?.EnqueueRaw02Rumble(packet, gain, sourceRight);
            right?.EnqueueRaw02Rumble(packet, gain, sourceRight);
        }
    }

    public async ValueTask SendNeutralRumbleAsync(CancellationToken cancellationToken)
    {
        JoyCon2SideBleLink? left;
        JoyCon2SideBleLink? right;
        lock (_gate)
        {
            left = _leftLink;
            right = _rightLink;
        }

        Task? tL = left is not null ? left.SendNeutralRumbleDirectAsync(cancellationToken).AsTask() : null;
        Task? tR = right is not null ? right.SendNeutralRumbleDirectAsync(cancellationToken).AsTask() : null;

        if (tL is not null && tR is not null) await Task.WhenAll(tL, tR).ConfigureAwait(false);
        else if (tL is not null) await tL.ConfigureAwait(false);
        else if (tR is not null) await tR.ConfigureAwait(false);
    }

    public async ValueTask SetPlayerLedAsync(byte ledMask, CancellationToken cancellationToken)
    {
        Volatile.Write(ref _lastPlayerLedMask, ledMask);
        if (!IsConnected || Volatile.Read(ref _disposed)) return;

        JoyCon2SideBleLink? left;
        JoyCon2SideBleLink? right;
        lock (_gate)
        {
            left = _leftLink;
            right = _rightLink;
        }

        Task? tL = left is not null ? left.SetPlayerLedAsync(ledMask, cancellationToken).AsTask() : null;
        Task? tR = right is not null ? right.SetPlayerLedAsync(ledMask, cancellationToken).AsTask() : null;

        if (tL is not null && tR is not null) await Task.WhenAll(tL, tR).ConfigureAwait(false);
        else if (tL is not null) await tL.ConfigureAwait(false);
        else if (tR is not null) await tR.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        JoyCon2SideBleLink? left;
        JoyCon2SideBleLink? right;
        Task? leftJoinTask;
        Task? rightJoinTask;
        CancellationTokenSource? sessionCts;
        CancellationTokenSource? mousePumpCts;
        Task? mousePumpTask;

        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _isConnected = false;
            left = _leftLink;
            right = _rightLink;
            _leftLink = null;
            _rightLink = null;
            leftJoinTask = _leftJoinTask;
            rightJoinTask = _rightJoinTask;
            _leftJoinTask = null;
            _rightJoinTask = null;
            sessionCts = _sessionCts;
            _sessionCts = null;
            mousePumpCts = _mousePumpCts;
            _mousePumpCts = null;
            mousePumpTask = _mousePumpTask;
            _mousePumpTask = null;
        }

        StopMissingSideWatcher();

        // Cancel in-flight hot-join tasks & mouse pump BEFORE disposing their CTS so they never see ObjectDisposedException.
        if (sessionCts is not null)
        {
            try { sessionCts.Cancel(); } catch { /* ignored */ }
        }
        if (mousePumpCts is not null)
        {
            try { mousePumpCts.Cancel(); } catch { /* ignored */ }
        }

        // Release any held mouse buttons under _mouseGate after _disposed = true so no frame callback can race past us.
        ReleaseMouseInputImmediately();

        if (left is not null)
        {
            left.FrameReceived -= OnSideFrameReceived;
            left.LinkDisconnected -= OnSideDisconnected;
        }
        if (right is not null)
        {
            right.FrameReceived -= OnSideFrameReceived;
            right.LinkDisconnected -= OnSideDisconnected;
        }

        var cleanupTasks = new List<Task>(5);
        if (left is not null) cleanupTasks.Add(left.DisposeAsync().AsTask());
        if (right is not null) cleanupTasks.Add(right.DisposeAsync().AsTask());
        if (leftJoinTask is not null) cleanupTasks.Add(leftJoinTask);
        if (rightJoinTask is not null) cleanupTasks.Add(rightJoinTask);
        if (mousePumpTask is not null) cleanupTasks.Add(mousePumpTask);

        if (cleanupTasks.Count > 0)
        {
            try
            {
                await Task.WhenAll(cleanupTasks).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch { /* best effort */ }
        }

        mousePumpCts?.Dispose();
        _mousePumpSignal.Dispose();
        sessionCts?.Dispose();
    }
}
