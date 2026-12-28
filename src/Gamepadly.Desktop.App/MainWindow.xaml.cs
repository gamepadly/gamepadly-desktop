using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Gamepadly.Desktop.Core.JoyCon2;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.PairingGuide;
using Gamepadly.Desktop.Core.Pro2;
using Gamepadly.Desktop.Windows.Driver;
using Gamepadly.Desktop.Windows.Runtime;
using Gamepadly.Desktop.Windows.Service;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Windows.Transport;
using WpfBrush = System.Windows.Media.Brush;

namespace Gamepadly.Desktop.App;

public partial class MainWindow : Window
{
    private sealed record DeviceComboItem(
        string? BleAddress,
        string? DeviceName,
        string Label,
        string? Pro1HidPath = null,
        ClassicBluetoothPro1Candidate? UnpairedPro1 = null,
        JoyCon2ConnectTarget? JoyCon2Target = null,
        string? JoyCon2Key = null)
    {
        public bool IsPro1 => !string.IsNullOrWhiteSpace(Pro1HidPath) || UnpairedPro1 is not null;
        public bool IsUnpairedPro1 => UnpairedPro1 is not null;
        public bool IsJoyCon2 => JoyCon2Target is not null;
        public override string ToString() => Label;
    }

    private static readonly TimeSpan AutoUpdateCheckInterval = TimeSpan.FromHours(12);

    private readonly BridgeControllerService _service;
    private readonly string _settingsPath;
    private readonly bool _isPortable;
    private readonly bool _isScreenshot;
    private readonly Func<Task> _requestExitAsync;
    private readonly Func<Action, Task> _requestExitForUpdateAsync;
    private readonly DispatcherTimer _telemetryTimer;
    private readonly DispatcherTimer _guardTimer;
    private readonly DispatcherTimer _saveDebounceTimer;
    private readonly DispatcherTimer _autoUpdateTimer;

    private BridgeSettings _settings;
    private readonly DeviceSelectionPolicy _selection = new();
    private CancellationTokenSource? _connectCts;
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _silentUpdateCts;
    private AppReleaseInfo? _availableRelease;
    private IReadOnlyList<BleScanCandidate>? _lastBleCandidates;
    private IReadOnlyList<ClassicBluetoothPro1Candidate>? _lastUnpairedPro1Candidates;
    private IReadOnlyList<PhysicalPro2UsbDevice> _detectedUsbDevices = [];
    private IReadOnlyList<PhysicalPro1Device> _detectedPro1Devices = [];
    private IReadOnlyList<string> _conflictingInputApps = [];
    private BridgeLifecycleState _lastLifecycle = BridgeLifecycleState.Disconnected;
    private bool _initializing = true;
    private bool _allowClose;
    private bool _driverInstalled;
    private bool _installingDriver;
    private bool _checkingOrUpdating;
    private bool _scanningBle;
    private long _lastBleScanCompletedTicks;
    private string? _liveScanSubtitle;
    private bool _switchingOutputProfile;
    private bool _guardBusy;
    private bool _settingsDirty;
    private bool _localScanNotFound;
    private bool _inSettingsView;
    private PairingControllerModel _selectedGuideModel = PairingControllerModel.Switch2Pro;
    private BridgeStatusSnapshot? _screenshotConnectedPreview;
    private BleScanFailureReason? _localErrorReason;
    private string? _localErrorMessage;

    public event Action<AppReleaseInfo?>? UpdateAvailabilityChanged;
    public event Action<AppReleaseInfo>? UpdateNotificationRequested;
    public event Action? LanguageChanged;

    public MainWindow(
        BridgeControllerService service,
        BridgeSettings initialSettings,
        string settingsPath,
        bool isPortable,
        Func<Task> requestExitAsync,
        Func<Action, Task> requestExitForUpdateAsync,
        bool isScreenshot = false)
    {
        InitializeComponent();

        _service = service;
        _settings = initialSettings.Sanitize();
        _settingsPath = settingsPath;
        _isPortable = isPortable;
        _isScreenshot = isScreenshot;
        _requestExitAsync = requestExitAsync;
        _requestExitForUpdateAsync = requestExitForUpdateAsync;

        Icon = AppIconFactory.CreateWindowIcon();
        MaxHeight = Math.Max(460, Math.Floor(SystemParameters.WorkArea.Height * 0.88));
        DevBuildBadge.Visibility = App.IsDevBuild ? Visibility.Visible : Visibility.Collapsed;
        string displayVersion = GetDisplayVersion();
        VersionText.Text = displayVersion;
        if (Environment.OSVersion.Version.Build < 22000)
        {
            WindowRootBorder.BorderThickness = new Thickness(1);
        }
        _detectedUsbDevices = _service.GetConnectedUsbDevices();
        _detectedPro1Devices = _service.GetConnectedPro1Devices();
        ApplyLocalizedLabels();
        PopulateInitialControls();

        _service.StateChanged += () => Dispatcher.BeginInvoke(RefreshFromService);
        _service.BleDeviceConnected += OnBleDeviceConnected;
        _service.JoyCon2Connected += OnJoyCon2Connected;

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _telemetryTimer.Tick += (_, _) =>
        {
            if (IsVisible && _service.Lifecycle == BridgeLifecycleState.Connected)
            {
                RefreshFromService();
            }
        };
        _telemetryTimer.Start();

        _guardTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _guardTimer.Tick += async (_, _) => await RunConnectedGuardTickAsync();
        _guardTimer.Start();

        _saveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _saveDebounceTimer.Tick += (_, _) =>
        {
            _saveDebounceTimer.Stop();
            FlushSettingsSafe();
        };

        _autoUpdateTimer = new DispatcherTimer { Interval = AutoUpdateCheckInterval };
        _autoUpdateTimer.Tick += (_, _) => _ = CheckForUpdatesSilentlyAsync(initialDelay: TimeSpan.Zero);

        IsVisibleChanged += (_, _) => UpdatePairingDemoPlaybackState();
        StateChanged += (_, _) => UpdatePairingDemoPlaybackState();

        _initializing = false;
        RefreshFromService();
    }

    public void AllowClose() => _allowClose = true;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyNativeWindowChrome();
    }

    private void ApplyNativeWindowChrome()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        try
        {
            // DWMWA_WINDOW_CORNER_PREFERENCE (33) = DWMWCP_ROUND (2)
            int cornerPref = 2;
            DwmSetWindowAttribute(hwnd, 33, ref cornerPref, sizeof(int));
        }
        catch { /* Win10 fallback uses WindowRootBorder */ }

        try
        {
            // DWMWA_BORDER_COLOR (34) = #E5E5EA in COLORREF (0x00BBGGRR)
            int borderBgr = 0x00EAE5E5;
            DwmSetWindowAttribute(hwnd, 34, ref borderBgr, sizeof(int));
        }
        catch { /* ignored on pre-Win11 */ }

        try
        {
            // Activate native DWM drop shadow on borderless windows
            var margins = new DwmMargins { Left = 1, Right = 1, Top = 1, Bottom = 1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);
        }
        catch { /* non-fatal */ }
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }

        PairingDemoCanvas.IsAnimating = false;
        try
        {
            DragMove();
        }
        catch
        {
            /* ignored */
        }
        finally
        {
            UpdatePairingDemoPlaybackState();
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnCloseToTrayClick(object sender, RoutedEventArgs e) =>
        Close();

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) =>
        ShowSettingsView();

    private void OnBackFromSettingsClick(object sender, RoutedEventArgs e) =>
        ShowHomeView();

    private void OnPairingGuideModelChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        _selectedGuideModel = GuideModelJoyCon2Radio.IsChecked == true
            ? PairingControllerModel.JoyCon2
            : GuideModelPro1Radio.IsChecked == true
                ? PairingControllerModel.Switch1Pro
                : PairingControllerModel.Switch2Pro;

        if (_service.Lifecycle is BridgeLifecycleState.Disconnected or BridgeLifecycleState.Error)
        {
            _scanCts?.Cancel();
            ClearLocalError();
            _selection.SelectModel(_selectedGuideModel switch
            {
                PairingControllerModel.Switch1Pro => ControllerKind.Switch1Pro,
                PairingControllerModel.JoyCon2 => ControllerKind.JoyCon2Pair,
                _ => ControllerKind.Switch2Pro
            });
            _detectedUsbDevices = _service.GetConnectedUsbDevices();
            _detectedPro1Devices = _service.GetConnectedPro1Devices();
            if (_selectedGuideModel == PairingControllerModel.JoyCon2)
            {
                bool modeChanged = false;
                if (_settings.ConnectionMode == ConnectionModePreference.Usb)
                {
                    _settings = _settings with { ConnectionMode = ConnectionModePreference.Ble };
                    bool prevInit = _initializing;
                    _initializing = true;
                    try
                    {
                        ModeAutoRadio.IsChecked = false;
                        ModeBleRadio.IsChecked = true;
                        ModeUsbRadio.IsChecked = false;
                    }
                    finally
                    {
                        _initializing = prevInit;
                    }

                    modeChanged = true;
                }

                DeviceComboItem? currentSel = BleDeviceCombo.SelectedItem as DeviceComboItem;
                string? targetJc2Key = currentSel?.IsJoyCon2 == true
                    ? currentSel.JoyCon2Key
                    : ResolveAvailableJoyCon2Key(_lastBleCandidates, _settings);
                if (modeChanged || currentSel?.IsJoyCon2 != true)
                {
                    RebuildDeviceList(
                        _lastBleCandidates,
                        selectedBleAddress: null,
                        selectedJoyCon2Key: targetJc2Key);
                }

                if (modeChanged)
                {
                    SaveSettingsSafe();
                }
            }
            else if (_selectedGuideModel == PairingControllerModel.Switch1Pro)
            {
                // A model card never selects a cached pairing or a sleeping BLE HID.
                RebuildDeviceList(_lastBleCandidates);
            }
            else if (_selectedGuideModel == PairingControllerModel.Switch2Pro)
            {
                RebuildDeviceList(_lastBleCandidates, selectedBleAddress: _settings.LastBleAddress);
            }
        }

        RefreshFromService();
    }

    private void OnModelCardClick(object sender, RoutedEventArgs e)
    {
        // An initial or automatically displayed model may already be checked before the first click.
        if (_selection.PreferredKind is null)
        {
            OnPairingGuideModelChanged(sender, e);
        }
    }

    private static string? ResolveAvailableJoyCon2Key(
        IReadOnlyList<BleScanCandidate>? candidates,
        BridgeSettings settings)
    {
        bool hasLeft = (candidates?.Any(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Left) == true) ||
                       !string.IsNullOrWhiteSpace(settings.LastJoyCon2LeftAddress);
        bool hasRight = (candidates?.Any(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Right) == true) ||
                        !string.IsNullOrWhiteSpace(settings.LastJoyCon2RightAddress);

        if (hasLeft && hasRight) return BridgeSettings.PreferredTargetJoyCon2Pair;
        if (hasLeft) return BridgeSettings.PreferredTargetJoyCon2Left;
        if (hasRight) return BridgeSettings.PreferredTargetJoyCon2Right;
        return null;
    }

    internal void ConfigureScreenshotPreview(
        PairingControllerModel? model,
        ConnectionModePreference? mode,
        double? frozenTimeSeconds,
        bool openSettings,
        BridgeStatusSnapshot? connectedPreview = null)
    {
        _screenshotConnectedPreview = connectedPreview;
        bool prevInit = _initializing;
        _initializing = true;
        try
        {
            if (mode.HasValue)
            {
                _settings = _settings with { ConnectionMode = mode.Value };
                ModeAutoRadio.IsChecked = mode.Value == ConnectionModePreference.Auto;
                ModeBleRadio.IsChecked = mode.Value == ConnectionModePreference.Ble;
                ModeUsbRadio.IsChecked = mode.Value == ConnectionModePreference.Usb;
            }

            if (model.HasValue)
            {
                _selectedGuideModel = model.Value;
                GuideModelPro2Radio.IsChecked = model.Value == PairingControllerModel.Switch2Pro;
                GuideModelJoyCon2Radio.IsChecked = model.Value == PairingControllerModel.JoyCon2;
                GuideModelPro1Radio.IsChecked = model.Value == PairingControllerModel.Switch1Pro;
            }

            if (_selectedGuideModel == PairingControllerModel.JoyCon2 &&
                _settings.ConnectionMode == ConnectionModePreference.Usb)
            {
                _settings = _settings with { ConnectionMode = ConnectionModePreference.Ble };
                ModeAutoRadio.IsChecked = false;
                ModeBleRadio.IsChecked = true;
                ModeUsbRadio.IsChecked = false;
            }

            PairingDemoCanvas.FrozenTimeSeconds = frozenTimeSeconds;
        }
        finally
        {
            _initializing = prevInit;
        }

        RefreshFromService();
        if (openSettings)
        {
            ShowSettingsView();
        }
    }

    private PairingDemoMode GetActivePairingDemoMode() =>
        _settings.ConnectionMode == ConnectionModePreference.Usb
            ? PairingDemoMode.WiredUsb
            : PairingDemoMode.Wireless;

    private void SetGuideModel(ControllerKind? kind)
    {
        _selectedGuideModel = kind switch
        {
            ControllerKind.Switch1Pro => PairingControllerModel.Switch1Pro,
            ControllerKind.JoyCon2Pair => PairingControllerModel.JoyCon2,
            _ => PairingControllerModel.Switch2Pro
        };
        bool prevInit = _initializing;
        _initializing = true;
        try
        {
            GuideModelPro2Radio.IsChecked = _selectedGuideModel == PairingControllerModel.Switch2Pro;
            GuideModelPro1Radio.IsChecked = _selectedGuideModel == PairingControllerModel.Switch1Pro;
            GuideModelJoyCon2Radio.IsChecked = _selectedGuideModel == PairingControllerModel.JoyCon2;
        }
        finally
        {
            _initializing = prevInit;
        }
    }

    private void UpdateControllerModelCards(bool isConnected, BridgeStatusSnapshot snap)
    {
        ControllerModelStripGrid.IsEnabled = snap.Lifecycle is BridgeLifecycleState.Disconnected or BridgeLifecycleState.Error;
        if (isConnected)
        {
            SetGuideModel(snap.ActiveControllerKind);
            PairingControllerModel activeModel = _selectedGuideModel;
            ControllerModelStripGrid.IsHitTestVisible = false;
            GuideModelPro2Radio.Opacity = activeModel == PairingControllerModel.Switch2Pro ? 1.0 : 0.40;
            GuideModelPro1Radio.Opacity = activeModel == PairingControllerModel.Switch1Pro ? 1.0 : 0.40;
            GuideModelJoyCon2Radio.Opacity = activeModel == PairingControllerModel.JoyCon2 ? 1.0 : 0.40;

            if (activeModel == PairingControllerModel.JoyCon2)
            {
                bool leftOn = snap.JoyCon2LeftConnected;
                bool rightOn = snap.JoyCon2RightConnected;
                GuideIconJoyCon2.LeftActive = leftOn || !rightOn;
                GuideIconJoyCon2.RightActive = rightOn || !leftOn;
            }
            else
            {
                GuideIconJoyCon2.LeftActive = true;
                GuideIconJoyCon2.RightActive = true;
            }
        }
        else
        {
            ControllerModelStripGrid.IsHitTestVisible = true;
            GuideModelPro2Radio.Opacity = 1.0;
            GuideModelPro1Radio.Opacity = 1.0;
            GuideModelJoyCon2Radio.Opacity = 1.0;
            GuideIconJoyCon2.LeftActive = true;
            GuideIconJoyCon2.RightActive = true;
        }
    }

    private void UpdatePairingGuideContent()
    {
        PairingDemoMode demoMode = GetActivePairingDemoMode();
        if (PairingDemoCanvas.ControllerModel != _selectedGuideModel)
        {
            PairingDemoCanvas.ControllerModel = _selectedGuideModel;
        }
        if (PairingDemoCanvas.DemoMode != demoMode)
        {
            PairingDemoCanvas.DemoMode = demoMode;
        }
        PairingGuideCaptionText.Text = UiText.FormatPairingGuideCaption(_selectedGuideModel, demoMode);
    }

    private void UpdatePairingDemoPlaybackState()
    {
        bool shouldAnimate = IsVisible &&
                             WindowState != WindowState.Minimized &&
                             !_inSettingsView &&
                             PairingDemoCardBorder.Visibility == Visibility.Visible;
        PairingDemoCanvas.IsAnimating = shouldAnimate;
    }

    public void ShowHomeView()
    {
        if (!_inSettingsView) return;
        _inSettingsView = false;
        HomeHeaderLeft.Visibility = Visibility.Visible;
        SettingsHeaderLeft.Visibility = Visibility.Collapsed;
        SettingsNavButton.Visibility = Visibility.Visible;
        HomeViewPanel.Visibility = Visibility.Visible;
        SettingsViewPanel.Visibility = Visibility.Collapsed;
        SettingsErrorBanner.Visibility = Visibility.Collapsed;
        AntiCheatInfoToolTip.IsOpen = false;
        MinHeight = 0;
        ContentScrollViewer.ScrollToTop();
        UpdatePairingDemoPlaybackState();
    }

    public void ShowSettingsView()
    {
        if (_inSettingsView) return;
        if (ActualHeight > 0)
        {
            double clamped = double.IsFinite(MaxHeight) && MaxHeight > 0
                ? Math.Min(ActualHeight, MaxHeight)
                : ActualHeight;
            MinHeight = clamped;
        }
        _inSettingsView = true;
        HomeHeaderLeft.Visibility = Visibility.Collapsed;
        SettingsHeaderLeft.Visibility = Visibility.Visible;
        SettingsNavButton.Visibility = Visibility.Collapsed;
        HomeViewPanel.Visibility = Visibility.Collapsed;
        SettingsViewPanel.Visibility = Visibility.Visible;
        ContentScrollViewer.ScrollToTop();
        UpdatePairingDemoPlaybackState();
    }

    private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _inSettingsView)
        {
            ShowHomeView();
            e.Handled = true;
        }
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isScreenshot || !IsLoaded || !IsVisible) return;

        Rect workArea = SystemParameters.WorkArea;
        MaxHeight = Math.Max(460, Math.Floor(workArea.Height * 0.88));
        if (_inSettingsView && MinHeight > MaxHeight)
        {
            MinHeight = MaxHeight;
        }
        if (Top + ActualHeight > workArea.Bottom)
        {
            Top = Math.Max(workArea.Top, workArea.Bottom - ActualHeight);
        }
    }

    private static string GetDisplayVersion()
    {
        string suffix = App.IsDevBuild ? "-dev" : string.Empty;
        string? infoVersion = typeof(MainWindow).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            string clean = infoVersion.Split('+')[0].Trim();
            if (clean.Length > 0)
            {
                string formatted = clean.StartsWith('v') ? clean : $"v{clean}";
                return formatted.EndsWith("-dev", StringComparison.OrdinalIgnoreCase) ? formatted : formatted + suffix;
            }
        }

        Version? v = typeof(MainWindow).Assembly.GetName().Version;
        string fallback = v is not null ? $"v{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "v0.1.0";
        return fallback + suffix;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            FlushSettingsSafe();
            if (!_checkingOrUpdating)
            {
                ShowHomeView();
            }
            PairingDemoCanvas.IsAnimating = false;
            // Hide cleanly to the single tray icon instead of terminating the active bridge.
            e.Cancel = true;
            Hide();
            return;
        }

        _saveDebounceTimer.Stop();
        FlushSettingsSafe();
        _telemetryTimer.Stop();
        _guardTimer.Stop();
        _autoUpdateTimer.Stop();
        CancelSilentUpdateCheck();
        _scanCts?.Cancel();
        _connectCts?.Cancel();
        base.OnClosing(e);
    }

    private void ApplyLocalizedLabels()
    {
        FontFamily = new System.Windows.Media.FontFamily(UiText.PreferredFontFamily);
        Title = App.AppDisplayName;
        MetricBatteryLabel.Text = UiText.MetricBattery;
        MetricRateLabel.Text = UiText.MetricRate;
        MetricVirtualLabel.Text = UiText.MetricVirtual;
        MetricGyroLabel.Text = UiText.MetricGyro;

        ModeAutoRadio.Content = UiText.ModeAuto;
        ModeBleRadio.Content = UiText.ModeBle;
        ModeUsbRadio.Content = UiText.ModeUsb;
        WirelessDeviceLabel.Text = UiText.WirelessDeviceLabel;
        if (!_scanningBle)
        {
            ScanButton.Content = UiText.BtnScan;
        }

        OutputModeLabel.Text = UiText.OutputLabel;
        FaceLayoutLabel.Text = UiText.FaceLayoutLabel;
        AntiCheatAutoPauseLabel.Text = UiText.AntiCheatAutoPauseLabel;
        string monitoredGames = string.Join(", ", EnvironmentGuard.MonitoredAntiCheatGameNames);
        string antiCheatTip = UiText.FormatAntiCheatAutoPauseTooltip(monitoredGames);
        AntiCheatInfoToolTipText.Text = antiCheatTip;
        AntiCheatInfoToolTipText.FontFamily = FontFamily;
        System.Windows.Automation.AutomationProperties.SetName(AntiCheatInfoButton, antiCheatTip);

        SectionBackButtonsLabel.Text = UiText.SectionBackButtons;
        GripLeftLabel.Text = UiText.GripLeftLabel;
        GripRightLabel.Text = UiText.GripRightLabel;
        ClearBackButtonsButton.Content = UiText.BtnClearBackButtons;
        UpdateBackButtonsSummary();

        SectionTuningLabel.Text = UiText.SectionTuning;
        DeadzoneLabel.Text = UiText.StickDeadzoneLabel;
        RumbleLabel.Text = UiText.RumbleGainLabel;
        JoyCon2OpticalMouseLabel.Text = UiText.JoyCon2OpticalMouseLabel;
        JoyCon2MouseActiveBadgeText.Text = UiText.JoyCon2MouseActiveTag;
        JoyCon2SidewaysModeLabel.Text = UiText.JoyCon2SidewaysModeLabel;
        JoyCon2MouseSpeedLabel.Text = UiText.JoyCon2MouseSpeedLabel;
        ResetCenterButton.Content = UiText.BtnResetCenter;
        ResetCenterButton.ToolTip = UiText.ResetCenterTooltip;
        ResetGyroButton.Content = UiText.BtnResetGyro;
        ResetGyroButton.ToolTip = UiText.ResetGyroTooltip;
        ResetTuningDefaultsButton.Content = UiText.BtnResetTuningDefaults;
        UpdateTuningSummary();

        DriverLabel.Text = UiText.DriverLabel;
        SettingsHeaderTitle.Text = UiText.SettingsTitle;
        SettingsNavButton.ToolTip = UiText.SettingsTitle;
        System.Windows.Automation.AutomationProperties.SetName(SettingsNavButton, UiText.SettingsTitle);
        BackFromSettingsButton.ToolTip = UiText.BackTooltip;
        System.Windows.Automation.AutomationProperties.SetName(BackFromSettingsButton, UiText.BackTooltip);
        SettingsGroupProtectionLabel.Text = UiText.SettingsGroupProtection;
        SettingsGroupGeneralLabel.Text = UiText.SettingsGroupGeneral;
        UpdateLabel.Text = UiText.UpdateLabel;
        if (!_checkingOrUpdating)
        {
            UpdateActionButton.Content = _availableRelease is not null ? UiText.BtnUpdateNow : UiText.BtnCheckUpdate;
        }
        if (_availableRelease is not null)
        {
            UpdateBadgeText.Text = UiText.UpdateAvailableTag(_availableRelease.Version);
        }
        LanguageLabel.Text = UiText.LanguageLabel;
        StartWithWindowsCheck.Content = UiText.StartWithWindowsLabel;
        AutoCheckUpdatesCheck.Content = UiText.AutoCheckUpdatesLabel;
        OnlineTestButtonText.Text = UiText.OnlineTestLabel;
        QuitAppButton.Content = UiText.QuitAppLabel;
        UpdatePairingGuideContent();
    }

    private void PopulateInitialControls()
    {
        ModeAutoRadio.IsChecked = _settings.ConnectionMode == ConnectionModePreference.Auto;
        ModeBleRadio.IsChecked = _settings.ConnectionMode == ConnectionModePreference.Ble;
        ModeUsbRadio.IsChecked = _settings.ConnectionMode == ConnectionModePreference.Usb;

        var (initialBleAddr, initialJc2Key) = _settings.ResolveInitialWirelessSelection();
        if (initialJc2Key is not null && _settings.ConnectionMode != ConnectionModePreference.Usb)
        {
            _selectedGuideModel = PairingControllerModel.JoyCon2;
            _selection.SelectModel(ControllerKind.JoyCon2Pair);
            GuideModelPro2Radio.IsChecked = false;
            GuideModelPro1Radio.IsChecked = false;
            GuideModelJoyCon2Radio.IsChecked = true;
        }

        RebuildDeviceList(
            _lastBleCandidates,
            selectedBleAddress: initialBleAddr,
            selectedJoyCon2Key: initialJc2Key);
        RebuildOutputAndLayoutLists(_settings.OutputProfile, _settings.FaceButtonLayout);
        RebuildBackButtonLists(_settings.GripLeftTarget, _settings.GripRightTarget);
        RebuildLanguageList(selectedCode: _settings.Language);

        DeadzoneSlider.Value = _settings.StickDeadzonePercent;
        DeadzoneValueText.Text = $"{_settings.StickDeadzonePercent:F0}%";

        double rumblePct = Math.Clamp(Math.Round(_settings.RumbleGain * 100.0), 0, 150);
        RumbleSlider.Value = rumblePct;
        RumbleValueText.Text = $"{rumblePct:F0}%";

        double mousePct = Math.Clamp(Math.Round(_settings.JoyCon2MouseSensitivity * 100.0), 30, 300);
        JoyCon2MouseSpeedSlider.Value = mousePct;
        JoyCon2MouseSpeedValueText.Text = $"{mousePct:F0}%";
        JoyCon2OpticalMouseCheck.IsChecked = _settings.JoyCon2OpticalMouseEnabled;
        JoyCon2SidewaysCheck.IsChecked = _settings.JoyCon2SingleSideHorizontal;

        UpdateBackButtonsSummary();
        UpdateTuningSummary();

        AntiCheatAutoPauseCheck.IsChecked = _settings.AntiCheatAutoPause;
        StartWithWindowsCheck.IsChecked = _isScreenshot ? _settings.StartWithWindows : StartupRegistration.IsEnabled();
        AutoCheckUpdatesCheck.IsChecked = _settings.CheckUpdatesOnLaunch;

        _service.ApplyTuning(_settings.StickDeadzonePercent, _settings.RumbleGain);
        _service.ApplyJoyCon2Options(_settings.JoyCon2OpticalMouseEnabled, _settings.JoyCon2MouseSensitivity, _settings.JoyCon2SingleSideHorizontal);
        _service.ApplyBackButtonMapping(_settings.GetBackButtonMapping());
        _service.ApplyFaceButtonLayout(_settings.FaceButtonLayout);
    }

    private void RebuildOutputAndLayoutLists(VirtualOutputProfile selectedProfile, FaceButtonLayout selectedLayout)
    {
        IReadOnlyList<OutputProfileChoice> outputChoices = UiText.GetOutputProfileChoices();
        IReadOnlyList<FaceButtonLayoutChoice> layoutChoices = UiText.GetFaceButtonLayoutChoices();

        bool prevInit = _initializing;
        _initializing = true;
        try
        {
            OutputProfileCombo.ItemsSource = outputChoices;
            int outIdx = 0;
            for (int i = 0; i < outputChoices.Count; i++)
            {
                if (outputChoices[i].Profile == selectedProfile)
                {
                    outIdx = i;
                    break;
                }
            }
            OutputProfileCombo.SelectedIndex = outIdx;

            FaceLayoutCombo.ItemsSource = layoutChoices;
            int layIdx = 0;
            for (int i = 0; i < layoutChoices.Count; i++)
            {
                if (layoutChoices[i].Layout == selectedLayout)
                {
                    layIdx = i;
                    break;
                }
            }
            FaceLayoutCombo.SelectedIndex = layIdx;
        }
        finally
        {
            _initializing = prevInit;
        }
    }

    private void RebuildBackButtonLists(BackButtonTarget leftTarget, BackButtonTarget rightTarget)
    {
        IReadOnlyList<BackButtonChoice> choices = UiText.GetBackButtonChoices();
        bool prevInit = _initializing;
        _initializing = true;
        try
        {
            GripLeftCombo.ItemsSource = choices;
            GripRightCombo.ItemsSource = choices;
            GripLeftCombo.SelectedIndex = FindBackButtonChoiceIndex(choices, leftTarget);
            GripRightCombo.SelectedIndex = FindBackButtonChoiceIndex(choices, rightTarget);
        }
        finally
        {
            _initializing = prevInit;
        }
    }

    private static int FindBackButtonChoiceIndex(IReadOnlyList<BackButtonChoice> choices, BackButtonTarget target)
    {
        for (int i = 0; i < choices.Count; i++)
        {
            if (choices[i].Target == target)
            {
                return i;
            }
        }
        return 0;
    }

    private void RebuildLanguageList(string selectedCode)
    {
        IReadOnlyList<LanguageChoice> choices = UiText.GetLanguageChoices();
        bool prevInit = _initializing;
        _initializing = true;
        try
        {
            LanguageCombo.ItemsSource = choices;
            int idx = -1;
            for (int i = 0; i < choices.Count; i++)
            {
                if (string.Equals(choices[i].Code, selectedCode, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }
            LanguageCombo.SelectedIndex = idx >= 0 ? idx : 0;
        }
        finally
        {
            _initializing = prevInit;
        }
    }

    private void RebuildDeviceList(
        IReadOnlyList<BleScanCandidate>? candidates = null,
        string? selectedBleAddress = null,
        string? selectedPro1HidPath = null,
        string? selectedJoyCon2Key = null,
        bool preserveUserChoice = false,
        JoyCon2ConnectTarget? selectedJoyCon2 = null)
    {
        var items = new List<DeviceComboItem> { new(null, null, UiText.NoDeviceRemembered) };
        var seenBle = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pro1Labels = new List<(string Label, string? Address, bool RequiresSync)>();

        foreach (PhysicalPro1Device p1 in _detectedPro1Devices)
        {
            if (_settings.ConnectionMode == ConnectionModePreference.Ble && p1.Bus != Pro1ConnectionBus.Bluetooth)
            {
                continue;
            }
            pro1Labels.Add((p1.DisplayLabel, p1.BluetoothAddress, false));
            items.Add(new DeviceComboItem(
                BleAddress: null,
                DeviceName: p1.ProductName,
                Label: p1.DisplayLabel,
                Pro1HidPath: p1.HidPath));
        }

        if (_settings.ConnectionMode != ConnectionModePreference.Usb && _lastUnpairedPro1Candidates is not null)
        {
            foreach (ClassicBluetoothPro1Candidate unpaired in _lastUnpairedPro1Candidates)
            {
                if (_detectedPro1Devices.Any(d =>
                        d.Bus == Pro1ConnectionBus.Bluetooth &&
                        Pro1BluetoothDiscovery.MatchesHidDeviceMac(d, unpaired.Address)))
                {
                    continue;
                }

                string displayName = string.IsNullOrWhiteSpace(unpaired.Name) ||
                                     unpaired.Name.Equals("Pro Controller", StringComparison.OrdinalIgnoreCase)
                    ? "Switch Pro"
                    : unpaired.Name;
                string statusTag = unpaired.NeedsRePair ? "SYNC" : UiText.UnpairedTag;
                string label = $"{displayName} (Bluetooth · {statusTag})";
                pro1Labels.Add((label, unpaired.Address, unpaired.NeedsRePair));

                items.Add(new DeviceComboItem(
                    BleAddress: null,
                    DeviceName: displayName,
                    Label: label,
                    UnpairedPro1: unpaired));
            }
        }

        string[] labels = DeviceSelectionPolicy.Pro1Labels(pro1Labels);
        for (int i = 0; i < labels.Length; i++)
        {
            items[i + 1] = items[i + 1] with { Label = labels[i] };
        }

        // Joy-Con 2 entries (combined L + R pair + all scanned sides + remembered fallback MACs)
        BleScanCandidate[] scannedJc2Lefts = candidates is null
            ? []
            : candidates.Where(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Left).ToArray();
        BleScanCandidate[] scannedJc2Rights = candidates is null
            ? []
            : candidates.Where(c => c.DeviceKind == Switch2BleDeviceKind.JoyCon2Right).ToArray();
        if (preserveUserChoice && _selection.ExplicitJoyCon2 is { } userChoice)
        {
            selectedJoyCon2 = userChoice;
        }
        var pairs = DeviceSelectionPolicy.JoyCon2Pairs(
            scannedJc2Lefts.FirstOrDefault()?.FormattedAddress, scannedJc2Rights.FirstOrDefault()?.FormattedAddress,
            _settings, selectedJoyCon2);
        static string? Tail(string? address) => address is { Length: >= 5 } ? address[^5..] : address;
        foreach (var pair in pairs)
        {
            items.Add(new DeviceComboItem(
                BleAddress: null,
                DeviceName: "Joy-Con 2 (L + R)",
                Label: pairs.Count == 1 ? "Joy-Con 2 (L + R)" : $"Joy-Con 2 (L + R) · {Tail(pair.LeftAddress)} + {Tail(pair.RightAddress)}",
                JoyCon2Target: pair,
                JoyCon2Key: "jc2:pair"));
        }

        for (int i = 0; i < scannedJc2Lefts.Length; i++)
        {
            BleScanCandidate c = scannedJc2Lefts[i];
            if (!seenBle.Add(c.FormattedAddress)) continue;
            items.Add(new DeviceComboItem(
                BleAddress: null,
                DeviceName: "Joy-Con 2 (L)",
                Label: $"Joy-Con 2 (L) ({c.FormattedAddress}) · {c.Rssi} dBm",
                JoyCon2Target: new JoyCon2ConnectTarget(c.FormattedAddress, null, AllowCompanionHotJoin: true, IsRememberedFallback: false),
                JoyCon2Key: i == 0 ? "jc2:left" : $"jc2:left:{c.FormattedAddress}"));
        }

        if (!string.IsNullOrWhiteSpace(_settings.LastJoyCon2LeftAddress) && seenBle.Add(_settings.LastJoyCon2LeftAddress))
        {
            items.Add(new DeviceComboItem(
                BleAddress: null,
                DeviceName: "Joy-Con 2 (L)",
                Label: $"Joy-Con 2 (L) ({_settings.LastJoyCon2LeftAddress})",
                JoyCon2Target: new JoyCon2ConnectTarget(_settings.LastJoyCon2LeftAddress, null, AllowCompanionHotJoin: true, IsRememberedFallback: true),
                JoyCon2Key: scannedJc2Lefts.Length == 0 ? "jc2:left" : $"jc2:left:{_settings.LastJoyCon2LeftAddress}"));
        }

        for (int i = 0; i < scannedJc2Rights.Length; i++)
        {
            BleScanCandidate c = scannedJc2Rights[i];
            if (!seenBle.Add(c.FormattedAddress)) continue;
            items.Add(new DeviceComboItem(
                BleAddress: null,
                DeviceName: "Joy-Con 2 (R)",
                Label: $"Joy-Con 2 (R) ({c.FormattedAddress}) · {c.Rssi} dBm",
                JoyCon2Target: new JoyCon2ConnectTarget(null, c.FormattedAddress, AllowCompanionHotJoin: true, IsRememberedFallback: false),
                JoyCon2Key: i == 0 ? "jc2:right" : $"jc2:right:{c.FormattedAddress}"));
        }

        if (!string.IsNullOrWhiteSpace(_settings.LastJoyCon2RightAddress) && seenBle.Add(_settings.LastJoyCon2RightAddress))
        {
            items.Add(new DeviceComboItem(
                BleAddress: null,
                DeviceName: "Joy-Con 2 (R)",
                Label: $"Joy-Con 2 (R) ({_settings.LastJoyCon2RightAddress})",
                JoyCon2Target: new JoyCon2ConnectTarget(null, _settings.LastJoyCon2RightAddress, AllowCompanionHotJoin: true, IsRememberedFallback: true),
                JoyCon2Key: scannedJc2Rights.Length == 0 ? "jc2:right" : $"jc2:right:{_settings.LastJoyCon2RightAddress}"));
        }

        if (!string.IsNullOrWhiteSpace(_settings.LastBleAddress) && seenBle.Add(_settings.LastBleAddress))
        {
            string devName = string.IsNullOrWhiteSpace(_settings.LastBleName) ? "Switch 2 Pro" : _settings.LastBleName;
            string label = $"{devName} ({_settings.LastBleAddress})";
            items.Add(new DeviceComboItem(_settings.LastBleAddress, devName, label));
        }

        if (candidates is not null)
        {
            foreach (BleScanCandidate c in candidates)
            {
                if (Pro2ProtocolConstants.IsJoyCon2(c.DeviceKind))
                {
                    continue;
                }
                if (seenBle.Add(c.FormattedAddress))
                {
                    items.Add(new DeviceComboItem(c.FormattedAddress, c.Name, $"{c.Name} ({c.FormattedAddress}) · {c.Rssi} dBm"));
                }
            }
        }

        bool prevInit = _initializing;
        _initializing = true;
        try
        {
            BleDeviceCombo.ItemsSource = items;
            int idx = preserveUserChoice ? items.FindIndex(IsUserSelected) : -1;
            if (idx < 0 && selectedJoyCon2 is not null)
            {
                idx = items.FindIndex(i => DeviceSelectionPolicy.MatchesJoyCon2(i.JoyCon2Target, selectedJoyCon2));
            }
            if (idx < 0 && !string.IsNullOrWhiteSpace(selectedJoyCon2Key))
            {
                idx = items.FindIndex(i => string.Equals(i.JoyCon2Key, selectedJoyCon2Key, StringComparison.OrdinalIgnoreCase));
            }
            if (idx < 0 && !string.IsNullOrWhiteSpace(selectedPro1HidPath))
            {
                idx = items.FindIndex(i => string.Equals(i.Pro1HidPath, selectedPro1HidPath, StringComparison.OrdinalIgnoreCase));
            }
            if (idx < 0 && !string.IsNullOrWhiteSpace(selectedBleAddress))
            {
                idx = items.FindIndex(i => string.Equals(i.BleAddress, selectedBleAddress, StringComparison.OrdinalIgnoreCase));
            }
            BleDeviceCombo.SelectedIndex = idx >= 0 ? idx : 0;
            if (preserveUserChoice && (idx < 0 || !IsUserSelected(items[idx])))
            {
                _selection.ClearDeviceChoice();
            }
        }
        finally
        {
            _initializing = prevInit;
        }
    }

    private bool IsUserSelected(DeviceComboItem item) =>
        _selection.IsUserSelected(item.Pro1HidPath, item.UnpairedPro1, item.BleAddress, item.JoyCon2Target);

    private void SyncOutputProfileSelection(VirtualOutputProfile profile)
    {
        if (OutputProfileCombo.SelectedItem is OutputProfileChoice current && current.Profile == profile)
        {
            return;
        }

        if (OutputProfileCombo.ItemsSource is IReadOnlyList<OutputProfileChoice> choices)
        {
            bool prevInit = _initializing;
            _initializing = true;
            try
            {
                for (int i = 0; i < choices.Count; i++)
                {
                    if (choices[i].Profile == profile)
                    {
                        OutputProfileCombo.SelectedIndex = i;
                        break;
                    }
                }
            }
            finally
            {
                _initializing = prevInit;
            }
        }
    }

    private static (string Value, string? Detail) FormatJoyCon2Battery(BridgeStatusSnapshot snap)
    {
        bool paired = snap.JoyCon2LeftConnected && snap.JoyCon2RightConnected;

        (string Value, string Detail) FormatSide(string side, BatteryInfo? battery)
        {
            BatteryInfo bat = battery ?? BatteryInfo.Empty;
            string? voltage = bat.VoltageMillivolts is >= 2800 and <= 4500
                ? $"{bat.VoltageMillivolts / 1000.0:F2} V" : null;
            string charging = bat.Charging ? UiText.ChargingSuffix : "";
            string value = bat.ApproximatePercent <= 100
                ? $"{side}≈{bat.ApproximatePercent}%"
                : $"{side} -";
            string detail = bat.HasLevel ? $"{value} ({bat.LevelNineScale}/9)" : value;
            if (voltage is not null)
            {
                detail += $" · {voltage}";
            }
            return (paired ? value : value + charging, detail + charging);
        }

        if (paired)
        {
            var left = FormatSide("L", snap.JoyCon2LeftBattery);
            var right = FormatSide("R", snap.JoyCon2RightBattery);
            return ($"{left.Value} {right.Value}", $"{left.Detail}\n{right.Detail}");
        }
        if (snap.JoyCon2LeftConnected) return FormatSide("L", snap.JoyCon2LeftBattery);
        if (snap.JoyCon2RightConnected) return FormatSide("R", snap.JoyCon2RightBattery);
        return ("-", null);
    }

    public void RefreshFromService()
    {
        if (_allowClose) return;

        BridgeStatusSnapshot snap = _screenshotConnectedPreview ?? _service.GetSnapshot();
        if (snap.Lifecycle != _lastLifecycle)
        {
            bool endingSession = _lastLifecycle is BridgeLifecycleState.Connected or BridgeLifecycleState.Disconnecting;
            bool wasActive = endingSession || _lastLifecycle == BridgeLifecycleState.Connecting;
            bool nowInactive = snap.Lifecycle is BridgeLifecycleState.Disconnected or BridgeLifecycleState.Error;
            _lastLifecycle = snap.Lifecycle;
            if (snap.Lifecycle is BridgeLifecycleState.Connecting or BridgeLifecycleState.Connected or BridgeLifecycleState.Error)
            {
                ClearLocalError();
            }
            if (wasActive && nowInactive)
            {
                _detectedUsbDevices = _service.GetConnectedUsbDevices();
                _detectedPro1Devices = _service.GetConnectedPro1Devices();
                _conflictingInputApps = [];
                if (_selection.PreferredKind is { } preferred)
                {
                    SetGuideModel(preferred);
                }
                RebuildDeviceListPreservingSelection(afterDisconnect: endingSession);
            }
            if (snap.Lifecycle == BridgeLifecycleState.Connected)
            {
                if (snap.ActiveControllerKind == ControllerKind.Switch1Pro)
                {
                    _lastUnpairedPro1Candidates = null;
                    _detectedPro1Devices = _service.GetConnectedPro1Devices();
                    _selection.Pro1Connected(snap.ActivePro1HidPath);
                    RebuildDeviceList(_lastBleCandidates, selectedPro1HidPath: snap.ActivePro1HidPath);
                }
                _ = RunConnectedGuardTickAsync();
            }
        }
        _driverInstalled = snap.DriverInstalled;

        var target = new WirelessScanTarget(_selection.PreferredKind);
        WirelessScanTarget? activeScan = _scanningBle ? target
            : snap.Lifecycle == BridgeLifecycleState.Connecting ? snap.ScanTarget : null;
        switch (snap.Lifecycle)
        {
            case BridgeLifecycleState.Connected:
                SetStatusDotBrush((WpfBrush)FindResource("SuccessDot"));
                StatusTitleText.Text = UiText.Connected;
                StatusSubtitleText.Text = snap.DeviceDescription ?? snap.TransportName ?? UiText.Connected;
                PrimaryActionButton.Content = UiText.BtnDisconnect;
                PrimaryActionButton.Style = (Style)FindResource("DangerSoftButtonStyle");
                PrimaryActionButton.IsEnabled = true;
                break;

            case BridgeLifecycleState.Connecting:
                SetStatusDotBrush((WpfBrush)FindResource("WarnDot"));
                StatusTitleText.Text = UiText.Connecting;
                StatusSubtitleText.Text = snap.ScanTarget is { } scan
                    ? UiText.FormatScanningHint(scan)
                    : string.IsNullOrWhiteSpace(snap.StatusDetail)
                        ? UiText.Connecting
                        : snap.StatusDetail.StartsWith("Pairing Switch Pro", StringComparison.OrdinalIgnoreCase)
                            ? UiText.PairingPro1Status
                            : snap.StatusDetail;
                PrimaryActionButton.Content = UiText.BtnCancel;
                PrimaryActionButton.Style = (Style)FindResource("OutlineButtonStyle");
                PrimaryActionButton.IsEnabled = true;
                break;

            case BridgeLifecycleState.Disconnecting:
                SetStatusDotBrush((WpfBrush)FindResource("WarnDot"));
                StatusTitleText.Text = UiText.Disconnecting;
                StatusSubtitleText.Text = UiText.Disconnecting;
                PrimaryActionButton.Content = UiText.Disconnecting;
                PrimaryActionButton.Style = (Style)FindResource("OutlineButtonStyle");
                PrimaryActionButton.IsEnabled = false;
                break;

            case BridgeLifecycleState.Error:
                if (_scanningBle)
                {
                    SetStatusDotBrush((WpfBrush)FindResource("WarnDot"));
                    StatusTitleText.Text = UiText.BtnScanning;
                    StatusSubtitleText.Text = _liveScanSubtitle ?? UiText.FormatScanningHint(target);
                    PrimaryActionButton.Content = UiText.BtnConnect;
                    PrimaryActionButton.Style = (Style)FindResource("PrimaryButtonStyle");
                    PrimaryActionButton.IsEnabled = true;
                }
                else
                {
                    SetStatusDotBrush((WpfBrush)FindResource("DangerInk"));
                    StatusTitleText.Text = UiText.ErrorTitle;
                    StatusSubtitleText.Text = UiText.ReadyHint;
                    PrimaryActionButton.Content = UiText.BtnConnect;
                    PrimaryActionButton.Style = (Style)FindResource("PrimaryButtonStyle");
                    PrimaryActionButton.IsEnabled = true;
                }
                break;

            default:
                if (_scanningBle)
                {
                    SetStatusDotBrush((WpfBrush)FindResource("WarnDot"));
                    StatusTitleText.Text = UiText.BtnScanning;
                    StatusSubtitleText.Text = _liveScanSubtitle ?? UiText.FormatScanningHint(target);
                    PrimaryActionButton.Content = UiText.BtnConnect;
                    PrimaryActionButton.Style = (Style)FindResource("PrimaryButtonStyle");
                    PrimaryActionButton.IsEnabled = true;
                }
                else
                {
                    SetStatusDotBrush((WpfBrush)FindResource("InkMuted"));
                    StatusTitleText.Text = UiText.Disconnected;
                    StatusSubtitleText.Text = UiText.ReadyHint;
                    PrimaryActionButton.Content = UiText.BtnConnect;
                    PrimaryActionButton.Style = (Style)FindResource("PrimaryButtonStyle");
                    PrimaryActionButton.IsEnabled = true;
                }
                break;
        }

        // Telemetry metrics
        bool isJoyCon2 = snap.ActiveControllerKind == ControllerKind.JoyCon2Pair;
        MetricBatteryColumn.MinWidth = isJoyCon2 && snap.JoyCon2LeftConnected && snap.JoyCon2RightConnected ? 106 : 0;
        if (snap.Lifecycle == BridgeLifecycleState.Connected)
        {
            HeaderSubtitleText.Text = snap.ActiveControllerKind switch
            {
                ControllerKind.Switch1Pro => "Switch Pro",
                ControllerKind.JoyCon2Pair => snap.JoyCon2LeftConnected && snap.JoyCon2RightConnected
                    ? "Joy-Con 2 (L + R)"
                    : snap.JoyCon2LeftConnected
                        ? "Joy-Con 2 (L)"
                        : snap.JoyCon2RightConnected
                            ? "Joy-Con 2 (R)"
                            : "Joy-Con 2",
                _ => "Switch 2 Pro"
            };

            if (isJoyCon2)
            {
                (MetricBatteryValue.Text, MetricBatteryValue.ToolTip) = FormatJoyCon2Battery(snap);
            }
            else
            {
                MetricBatteryValue.ToolTip = null;
                BatteryInfo bat = snap.LatestState.Battery;
                if (bat.HasLevel)
                {
                    MetricBatteryValue.Text = $"{bat.ApproximatePercent}%{(bat.Charging ? UiText.ChargingSuffix : "")}";
                }
                else if (bat.VoltageMillivolts > 0)
                {
                    MetricBatteryValue.Text = $"{bat.VoltageMillivolts / 1000.0:F2}V";
                }
                else
                {
                    MetricBatteryValue.Text = "—";
                }
            }

            MetricRateValue.Text = snap.InputRateHz >= 1 ? $"{snap.InputRateHz:F0} Hz" : "—";

            bool isXbox360 = (_switchingOutputProfile
                ? _settings.OutputProfile
                : snap.ActiveOutputProfile ?? _settings.OutputProfile) == VirtualOutputProfile.Xbox360;
            string virtualTag = isXbox360 ? "Xbox 360" : "Pro 1";
            MetricVirtualValue.Text = _switchingOutputProfile
                ? "…"
                : snap.VirtualVhciPort.HasValue
                    ? $"{virtualTag} #{snap.VirtualVhciPort.Value}"
                    : isXbox360
                        ? virtualTag
                        : $"{virtualTag} · 0x{snap.VirtualReportMode:X2}";
            MetricGyroValue.Text = isXbox360
                ? "—"
                : snap.ImuEnabled ? UiText.GyroOn : UiText.GyroIdle;
        }
        else
        {
            HeaderSubtitleText.Text = activeScan?.ModelName ?? "Switch Pro & Joy-Con 2";
            MetricBatteryValue.ToolTip = null;
            MetricBatteryValue.Text = "—";
            MetricRateValue.Text = "—";
            MetricVirtualValue.Text = "—";
            MetricGyroValue.Text = "—";
        }

        bool editable = snap.Lifecycle is BridgeLifecycleState.Disconnected or BridgeLifecycleState.Error;
        bool canEditConnection = editable && !_scanningBle;
        bool isConnected = snap.Lifecycle == BridgeLifecycleState.Connected;
        bool canEditAutoPause = !_switchingOutputProfile && (editable || isConnected);
        AntiCheatAutoPauseCheck.IsEnabled = canEditAutoPause;
        AntiCheatAutoPauseLabel.IsEnabled = canEditAutoPause;
        bool isConnectedUsb = isConnected &&
                              snap.TransportName?.Contains("USB", StringComparison.OrdinalIgnoreCase) == true;
        bool isConnectedBle = isConnected && !isConnectedUsb;
        bool showWiredRow = isConnectedUsb || (!isConnectedBle && _settings.ConnectionMode == ConnectionModePreference.Usb);

        // Contextual advisory banner (anti-cheat auto-pause / Switch 1 Pro Steam conflict / BT pairing boundary)
        DeviceComboItem? selectedItem = BleDeviceCombo.SelectedItem as DeviceComboItem;
        string? advisory = null;
        if (snap.Lifecycle == BridgeLifecycleState.Disconnected && !string.IsNullOrWhiteSpace(snap.PausedForProcess))
        {
            advisory = UiText.FormatAntiCheatPausedHint(snap.PausedForProcess);
        }
        else if (snap.Lifecycle == BridgeLifecycleState.Connected &&
                 snap.ActiveControllerKind == ControllerKind.Switch1Pro &&
                 !snap.IsDevVirtualUsbip &&
                 _conflictingInputApps.Count > 0)
        {
            string conflictApps = string.Join(", ", _conflictingInputApps.Take(2));
            advisory = isConnectedUsb
                ? UiText.FormatPro1ConflictHint(conflictApps)
                : UiText.FormatPro1BluetoothConflictHint(conflictApps);
        }
        else if (snap.Lifecycle is BridgeLifecycleState.Disconnected or BridgeLifecycleState.Error &&
                 !showWiredRow &&
                 _selection.PreferredKind == ControllerKind.Switch1Pro &&
                 (selectedItem?.IsPro1 != true || selectedItem.IsUnpairedPro1))
        {
            advisory = UiText.Pro1BluetoothHint;
        }

        if (!string.IsNullOrWhiteSpace(advisory))
        {
            AdvisoryBannerText.Text = advisory;
            AdvisoryBanner.Visibility = Visibility.Visible;
        }
        else
        {
            AdvisoryBanner.Visibility = Visibility.Collapsed;
        }

        // Error banner (local scan diagnostics take precedence until cleared by next action)
        if (_localScanNotFound)
        {
            ErrorBannerText.Text = UiText.FormatScanNotFound(target);
            ErrorBanner.Visibility = Visibility.Visible;
        }
        else if (_localErrorReason.HasValue)
        {
            ErrorBannerText.Text = UiText.FormatBleScanError(_localErrorReason.Value, _localErrorMessage);
            ErrorBanner.Visibility = Visibility.Visible;
        }
        else if (!string.IsNullOrWhiteSpace(_localErrorMessage))
        {
            ErrorBannerText.Text = _localErrorMessage;
            ErrorBanner.Visibility = Visibility.Visible;
        }
        else if (snap.Lifecycle == BridgeLifecycleState.Error && snap.ScanTarget is { } missed)
        {
            ErrorBannerText.Text = UiText.FormatScanNotFound(missed);
            ErrorBanner.Visibility = !_scanningBle && !showWiredRow && missed == target
                ? Visibility.Visible : Visibility.Collapsed;
        }
        else if (snap.ErrorReason.HasValue)
        {
            ErrorBannerText.Text = UiText.FormatBleScanError(snap.ErrorReason.Value, snap.ErrorMessage);
            ErrorBanner.Visibility = Visibility.Visible;
        }
        else if (!string.IsNullOrWhiteSpace(snap.ErrorMessage))
        {
            bool requiresSync = snap.ErrorMessage == BridgeControllerService.Pro1RePairSelectionRequiredMessage;
            ErrorBannerText.Text = requiresSync ? UiText.Pro1RePairSelectionRequired : snap.ErrorMessage;
            ErrorBanner.Visibility = requiresSync && (showWiredRow || selectedItem?.IsPro1 == true ||
                _selection.PreferredKind is ControllerKind.Switch2Pro or ControllerKind.JoyCon2Pair)
                ? Visibility.Collapsed : Visibility.Visible;
        }
        else if (snap.Lifecycle != BridgeLifecycleState.Error)
        {
            ErrorBanner.Visibility = Visibility.Collapsed;
        }

        // Driver notice banner: hidden when driver is ready to keep the panel uncluttered;
        // shown prominently only when missing or actively installing.
        if (snap.DriverInstalled && !_installingDriver)
        {
            DriverNoticeBanner.Visibility = Visibility.Collapsed;
        }
        else
        {
            DriverNoticeBanner.Visibility = Visibility.Visible;
            DriverStatusInlineText.Text = $" · {UiText.DriverMissing}";
            if (!_installingDriver)
            {
                DriverActionButton.Style = (Style)FindResource("CompactPrimaryButtonStyle");
                DriverActionButton.Content = UiText.BtnInstallDriver;
                DriverActionButton.IsEnabled = true;
            }
        }

        TelemetryStripGrid.Visibility = isConnected ? Visibility.Visible : Visibility.Collapsed;
        OnlineTestButton.Visibility = isConnected ? Visibility.Visible : Visibility.Collapsed;
        PairingDemoCardBorder.Visibility = isConnected ? Visibility.Collapsed : Visibility.Visible;
        UpdateControllerModelCards(isConnected, snap);
        UpdatePairingGuideContent();
        UpdatePairingDemoPlaybackState();

        bool joyCon2Selected = !isConnected && _selectedGuideModel == PairingControllerModel.JoyCon2;
        ModeAutoRadio.IsEnabled = canEditConnection;
        ModeBleRadio.IsEnabled = canEditConnection;
        ModeUsbRadio.IsEnabled = canEditConnection && !joyCon2Selected;
        ModeUsbRadio.ToolTip = joyCon2Selected ? UiText.GuideJoyCon2UsbTooltip : null;
        OutputProfileCombo.IsEnabled = (canEditConnection || (isConnected && !snap.IsDevVirtualUsbip)) && !_switchingOutputProfile;

        VirtualOutputProfile displayedOutput = _switchingOutputProfile
            ? _settings.OutputProfile
            : isConnected && snap.ActiveOutputProfile.HasValue
                ? snap.ActiveOutputProfile.Value
                : _settings.OutputProfile;
        SyncOutputProfileSelection(displayedOutput);
        FaceLayoutRow.Visibility = displayedOutput == VirtualOutputProfile.Xbox360
            ? Visibility.Visible
            : Visibility.Collapsed;

        bool showBackButtons = isConnected && snap.ActiveControllerKind == ControllerKind.Switch2Pro;
        BackButtonsSection.Visibility = showBackButtons ? Visibility.Visible : Visibility.Collapsed;
        if (!showBackButtons && BackButtonsDisclosureToggle.IsChecked == true)
        {
            BackButtonsDisclosureToggle.IsChecked = false;
        }

        bool showJoyCon2 = isConnected && snap.ActiveControllerKind == ControllerKind.JoyCon2Pair;
        JoyCon2Section.Visibility = showJoyCon2 ? Visibility.Visible : Visibility.Collapsed;
        JoyCon2MouseActiveBadge.Visibility = showJoyCon2 && snap.JoyCon2MouseActive
            ? Visibility.Visible
            : Visibility.Collapsed;
        JoyCon2SidewaysRow.Visibility = showJoyCon2 && (snap.JoyCon2LeftConnected ^ snap.JoyCon2RightConnected)
            ? Visibility.Visible
            : Visibility.Collapsed;
        JoyCon2MouseSpeedRow.Visibility = showJoyCon2 ? Visibility.Visible : Visibility.Collapsed;

        ResetCenterButton.IsEnabled = isConnected;
        ResetGyroButton.IsEnabled = isConnected && displayedOutput != VirtualOutputProfile.Xbox360;
        ResetTuningDefaultsButton.IsEnabled = isConnected ||
                                              Math.Abs(_settings.StickDeadzonePercent - StickDeadzoneConfig.DefaultPercent) > 0.01 ||
                                              Math.Abs(_settings.RumbleGain - 1.0) > 0.005 ||
                                              Math.Abs(_settings.JoyCon2MouseSensitivity - 1.0) > 0.005;

        if (showWiredRow)
        {
            WirelessDeviceLabel.Text = UiText.WiredDeviceLabel;
            BleDeviceCombo.Visibility = Visibility.Collapsed;
            WiredDeviceBox.Visibility = Visibility.Visible;

            if (isConnectedUsb)
            {
                WiredDeviceText.Text = snap.DeviceDescription ?? "Switch 2 Pro (USB-C)";
                WiredDeviceText.Foreground = (WpfBrush)FindResource("InkPrimary");
                WiredDeviceBox.Opacity = 0.72;
            }
            else
            {
                string? wired = _selection.WiredPreview(_detectedUsbDevices, _detectedPro1Devices);
                WiredDeviceText.Text = wired ?? UiText.NoUsbDeviceDetected;
                WiredDeviceText.Foreground = (WpfBrush)FindResource(wired is null ? "InkMuted" : "InkPrimary");
                WiredDeviceBox.Opacity = 1.0;
            }

            ScanButton.Content = UiText.BtnRefresh;
            ScanButton.IsEnabled = canEditConnection;
        }
        else
        {
            WirelessDeviceLabel.Text = UiText.WirelessDeviceLabel;
            WiredDeviceBox.Visibility = Visibility.Collapsed;
            BleDeviceCombo.Visibility = Visibility.Visible;
            BleDeviceCombo.IsEnabled = canEditConnection;
            if (!_scanningBle)
            {
                ScanButton.Content = UiText.BtnScan;
            }
            ScanButton.IsEnabled = canEditConnection;
        }
    }

    private void ClearLocalError()
    {
        _localScanNotFound = false;
        _localErrorReason = null;
        _localErrorMessage = null;
    }

    public async Task TriggerConnectAsync()
    {
        ClearLocalError();
        ErrorBanner.Visibility = Visibility.Collapsed;
        _scanCts?.Cancel();
        _connectCts?.Cancel();
        _connectCts?.Dispose();
        _connectCts = new CancellationTokenSource();

        string? selectedAddr = null;
        string? selectedPro1Path = null;
        ClassicBluetoothPro1Candidate? selectedUnpairedPro1 = null;
        JoyCon2ConnectTarget? selectedJoyCon2 = null;
        bool isUserSelectedDevice = false;
        if (_settings.ConnectionMode != ConnectionModePreference.Usb)
        {
            DeviceComboItem? selected = BleDeviceCombo.SelectedItem as DeviceComboItem;
            isUserSelectedDevice = selected is not null && IsUserSelected(selected);
            selectedAddr = selected?.BleAddress;
            if (isUserSelectedDevice)
            {
                selectedPro1Path = selected?.Pro1HidPath;
                selectedUnpairedPro1 = selected?.UnpairedPro1;
            }
            selectedJoyCon2 = selected?.JoyCon2Target;

            if (selectedJoyCon2 is null && _selection.PreferredKind == ControllerKind.JoyCon2Pair)
            {
                selectedJoyCon2 = new JoyCon2ConnectTarget(
                    LeftAddress: null,
                    RightAddress: null,
                    AllowCompanionHotJoin: true,
                    IsRememberedFallback: false);
            }
        }
        bool fromFreshScan = IsSelectionFromFreshScan(selectedAddr, selectedJoyCon2);
        await _service.ConnectAsync(
            _settings,
            explicitBleAddress: selectedAddr,
            ct: _connectCts.Token,
            explicitPro1HidPath: selectedPro1Path,
            allowPro1ToPro1: true,
            explicitUnpairedPro1: selectedUnpairedPro1,
            explicitJoyCon2: selectedJoyCon2,
            addressesFromFreshScan: fromFreshScan,
            preferredControllerKind: _selection.PreferredKind,
            isUserSelectedDevice: isUserSelectedDevice);
    }

    private bool IsSelectionFromFreshScan(string? selectedBleAddress, JoyCon2ConnectTarget? selectedJoyCon2)
    {
        if (_lastBleScanCompletedTicks <= 0 ||
            _lastBleCandidates is null ||
            _lastBleCandidates.Count == 0 ||
            Stopwatch.GetElapsedTime(_lastBleScanCompletedTicks).TotalSeconds > 20.0)
        {
            return false;
        }

        if (selectedJoyCon2 is not null)
        {
            bool hasLeft = !string.IsNullOrWhiteSpace(selectedJoyCon2.LeftAddress);
            bool hasRight = !string.IsNullOrWhiteSpace(selectedJoyCon2.RightAddress);
            return (hasLeft || hasRight) &&
                   (!hasLeft || _lastBleCandidates.Any(c => string.Equals(c.FormattedAddress, selectedJoyCon2.LeftAddress, StringComparison.OrdinalIgnoreCase))) &&
                   (!hasRight || _lastBleCandidates.Any(c => string.Equals(c.FormattedAddress, selectedJoyCon2.RightAddress, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(selectedBleAddress))
        {
            return _lastBleCandidates.Any(c => string.Equals(c.FormattedAddress, selectedBleAddress, StringComparison.OrdinalIgnoreCase));
        }

        return false;
    }

    public void CancelInFlightOperations()
    {
        try { _scanCts?.Cancel(); } catch { /* ignored */ }
        try { _connectCts?.Cancel(); } catch { /* ignored */ }
    }

    private async Task RunConnectedGuardTickAsync()
    {
        if (_guardBusy || _switchingOutputProfile || _allowClose || _service.Lifecycle != BridgeLifecycleState.Connected)
        {
            return;
        }

        _guardBusy = true;
        try
        {
            IReadOnlyList<string> runningProcesses = await Task.Run(EnvironmentGuard.SnapshotRunningProcessNames);
            if (_allowClose || _service.Lifecycle != BridgeLifecycleState.Connected)
            {
                return;
            }

            string? paused = await _service.CheckAntiCheatAutoPauseAsync(_settings.AntiCheatAutoPause, runningProcesses);
            if (!string.IsNullOrEmpty(paused))
            {
                RefreshFromService();
                return;
            }

            BridgeStatusSnapshot snap = _screenshotConnectedPreview ?? _service.GetSnapshot();
            if (snap.Lifecycle == BridgeLifecycleState.Connected &&
                snap.ActiveControllerKind == ControllerKind.Switch1Pro &&
                !snap.IsDevVirtualUsbip)
            {
                IReadOnlyList<string> apps = EnvironmentGuard.FindConflictingInputApps(runningProcesses);
                if (!apps.SequenceEqual(_conflictingInputApps, StringComparer.OrdinalIgnoreCase))
                {
                    _conflictingInputApps = apps;
                    RefreshFromService();
                }
            }
            else if (_conflictingInputApps.Count > 0)
            {
                _conflictingInputApps = [];
                RefreshFromService();
            }
        }
        catch { /* best effort */ }
        finally
        {
            _guardBusy = false;
        }
    }

    public async Task TriggerDisconnectAsync()
    {
        ClearLocalError();
        _connectCts?.Cancel();
        await _service.DisconnectAsync();
    }

    public void StartAutoUpdateMonitor()
    {
        SyncAutoUpdateTimer();
        if (_settings.CheckUpdatesOnLaunch)
        {
            _ = CheckForUpdatesSilentlyAsync(initialDelay: TimeSpan.FromSeconds(3));
        }
    }

    public async Task CheckForUpdatesSilentlyAsync(TimeSpan? initialDelay = null)
    {
        if (!_settings.CheckUpdatesOnLaunch || _checkingOrUpdating || _silentUpdateCts is not null || _allowClose)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _silentUpdateCts = cts;
        CancellationToken ct = cts.Token;

        try
        {
            if (initialDelay is { } delay && delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, ct);
            }

            if (ct.IsCancellationRequested || !_settings.CheckUpdatesOnLaunch || _checkingOrUpdating || _allowClose)
            {
                return;
            }

            AppUpdateCheckResult res = await AppUpdateManager.CheckForUpdateAsync(
                AppUpdateManager.GetCurrentAppVersion(),
                ct);

            if (ct.IsCancellationRequested || !_settings.CheckUpdatesOnLaunch || _allowClose)
            {
                return;
            }

            if (res.Success && res.UpdateAvailable && res.Release is not null)
            {
                SetAvailableRelease(res.Release);
                if (AppUpdateManager.ShouldNotifyUpdate(res.Release.Version, _settings.LastNotifiedUpdateVersion))
                {
                    _settings = _settings with { LastNotifiedUpdateVersion = res.Release.Version };
                    SaveSettingsSafe();
                    UpdateNotificationRequested?.Invoke(res.Release);
                }
            }
        }
        catch { /* silent background check never surfaces network errors */ }
        finally
        {
            if (ReferenceEquals(_silentUpdateCts, cts))
            {
                _silentUpdateCts = null;
            }
            cts.Dispose();
        }
    }

    private void SyncAutoUpdateTimer()
    {
        if (_settings.CheckUpdatesOnLaunch && !_allowClose)
        {
            if (!_autoUpdateTimer.IsEnabled)
            {
                _autoUpdateTimer.Start();
            }
        }
        else
        {
            _autoUpdateTimer.Stop();
            CancelSilentUpdateCheck();
        }
    }

    private void CancelSilentUpdateCheck()
    {
        CancellationTokenSource? cts = _silentUpdateCts;
        _silentUpdateCts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { /* ignored */ }
        }
    }

    public Task TriggerUpdateActionAsync()
    {
        ShowHomeView();
        return ExecuteUpdateActionAsync();
    }

    private void SetAvailableRelease(AppReleaseInfo? release)
    {
        _availableRelease = release;
        if (release is not null)
        {
            VersionText.Visibility = Visibility.Collapsed;
            UpdateBadge.Visibility = Visibility.Visible;
            UpdateBadgeText.Text = UiText.UpdateAvailableTag(release.Version);
            UpdateActionButton.Style = (Style)FindResource("CompactPrimaryButtonStyle");
            UpdateActionButton.Content = UiText.BtnUpdateNow;
        }
        else
        {
            VersionText.Visibility = Visibility.Visible;
            VersionText.Text = GetDisplayVersion();
            UpdateBadge.Visibility = Visibility.Collapsed;
            UpdateActionButton.Style = (Style)FindResource("CompactSecondaryButtonStyle");
            UpdateActionButton.Content = UiText.BtnCheckUpdate;
        }

        UpdateAvailabilityChanged?.Invoke(release);
    }

    private async void OnUpdateActionClick(object sender, RoutedEventArgs e) =>
        await ExecuteUpdateActionAsync();

    private async Task ExecuteUpdateActionAsync()
    {
        if (_checkingOrUpdating) return;
        _checkingOrUpdating = true;
        UpdateActionButton.IsEnabled = false;
        ErrorBanner.Visibility = Visibility.Collapsed;

        try
        {
            if (_availableRelease is null)
            {
                UpdateActionButton.Content = UiText.BtnCheckingUpdate;
                AppUpdateCheckResult check = await AppUpdateManager.CheckForUpdateAsync(AppUpdateManager.GetCurrentAppVersion());
                if (!check.Success)
                {
                    ErrorBannerText.Text = check.ErrorMessage ?? "Update check failed.";
                    ErrorBanner.Visibility = Visibility.Visible;
                    UpdateActionButton.Content = UiText.BtnCheckUpdate;
                    return;
                }

                if (check.UpdateAvailable && check.Release is not null)
                {
                    SetAvailableRelease(check.Release);
                    if (AppUpdateManager.ShouldNotifyUpdate(check.Release.Version, _settings.LastNotifiedUpdateVersion))
                    {
                        _settings = _settings with { LastNotifiedUpdateVersion = check.Release.Version };
                        SaveSettingsSafe();
                    }
                    return;
                }

                UpdateActionButton.Content = UiText.UpdateUpToDate;
                await Task.Delay(2500);
                if (_availableRelease is null)
                {
                    UpdateActionButton.Content = UiText.BtnCheckUpdate;
                }
                return;
            }

            AppReleaseInfo release = _availableRelease;
            string currentExe = Environment.ProcessPath ?? string.Empty;
            bool isInstaller = AppDeploymentManager.IsInstallerManaged(currentExe);
            bool isSingleFile = AppDeploymentManager.IsSingleFilePublishedBinary(currentExe);

            // Unpacked dev/dotnet-run builds and explicit -Dev binaries open the GitHub Release page cleanly instead of self-swapping.
            if (App.IsDevBuild || (!isInstaller && !isSingleFile))
            {
                Process.Start(new ProcessStartInfo(release.HtmlUrl) { UseShellExecute = true });
                return;
            }

            MessageBoxResult confirm = System.Windows.MessageBox.Show(
                this,
                UiText.UpdateConfirmBody(release.Version, isInstaller),
                UiText.AppTitle,
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
            {
                return;
            }

            string targetPath = isInstaller
                ? Path.Combine(Path.GetTempPath(), release.SetupAssetName)
                : currentExe + ".new";

            var progress = new Progress<(string Stage, int? Percent)>(p =>
            {
                UpdateActionButton.Content = p.Stage switch
                {
                    "downloading" => UiText.UpdateDownloading(p.Percent),
                    "verifying" or "verifying-sums" => UiText.UpdateVerifying,
                    _ => UiText.BtnUpdateNow
                };
            });

            UpdateActionButton.Content = UiText.UpdateDownloading(0);
            AppUpdateDownloadResult download = await AppUpdateManager.DownloadAndVerifyAssetAsync(
                release,
                useSetupInstaller: isInstaller,
                destinationPath: targetPath,
                progress: progress);

            if (!download.Success || string.IsNullOrEmpty(download.DownloadedPath))
            {
                ErrorBannerText.Text = download.ErrorMessage ?? "Update download failed.";
                ErrorBanner.Visibility = Visibility.Visible;
                UpdateActionButton.Content = UiText.BtnUpdateNow;
                return;
            }

            UpdateActionButton.Content = UiText.UpdateRestarting;
            string verifiedFile = download.DownloadedPath;
            int currentPid = Environment.ProcessId;
            string relaunchArgs = _isPortable
                ? $"--portable --no-relocate --wait-pid {currentPid}"
                : $"--no-relocate --wait-pid {currentPid}";

            await _requestExitForUpdateAsync(() =>
            {
                if (isInstaller)
                {
                    AppDeploymentManager.LaunchDetached(verifiedFile, string.Empty, useShellExecute: true);
                }
                else
                {
                    AppDeploymentManager.AtomicSwapBinary(currentExe, verifiedFile);
                    AppDeploymentManager.LaunchDetached(currentExe, relaunchArgs, useShellExecute: false);
                }
            });
        }
        catch (Exception ex)
        {
            ErrorBannerText.Text = ex.Message;
            ErrorBanner.Visibility = Visibility.Visible;
            UpdateActionButton.Content = _availableRelease is not null ? UiText.BtnUpdateNow : UiText.BtnCheckUpdate;
        }
        finally
        {
            _checkingOrUpdating = false;
            if (!_allowClose)
            {
                UpdateActionButton.IsEnabled = true;
            }
        }
    }

    private async void OnPrimaryActionClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_service.Lifecycle is BridgeLifecycleState.Connected or BridgeLifecycleState.Connecting)
            {
                await TriggerDisconnectAsync();
            }
            else
            {
                await TriggerConnectAsync();
            }
        }
        catch (BleScanException bleEx)
        {
            ErrorBannerText.Text = UiText.FormatBleScanError(bleEx.Reason, bleEx.Message);
            ErrorBanner.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            ErrorBannerText.Text = ex.Message;
            ErrorBanner.Visibility = Visibility.Visible;
        }
    }

    private async void OnScanClick(object sender, RoutedEventArgs e)
    {
        if (_scanningBle || _service.Lifecycle is not (BridgeLifecycleState.Disconnected or BridgeLifecycleState.Error))
        {
            return;
        }

        ClearLocalError();
        _detectedUsbDevices = _service.GetConnectedUsbDevices();
        _detectedPro1Devices = _service.GetConnectedPro1Devices();

        if (_settings.ConnectionMode == ConnectionModePreference.Usb)
        {
            ErrorBanner.Visibility = Visibility.Collapsed;
            RefreshFromService();
            return;
        }

        _scanningBle = true;
        _liveScanSubtitle = null;
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var scanCts = new CancellationTokenSource();
        _scanCts = scanCts;
        ScanButton.Content = UiText.BtnScanning;
        ErrorBanner.Visibility = Visibility.Collapsed;
        RefreshFromService();

        try
        {
            TimeSpan scanDuration = TimeSpan.FromSeconds(12);
            using var bleSoftStopCts = new CancellationTokenSource();
            using var btScanCts = CancellationTokenSource.CreateLinkedTokenSource(scanCts.Token);
            using var pro1HidCts = CancellationTokenSource.CreateLinkedTokenSource(scanCts.Token);
            void OnLiveBleCandidate(BleScanCandidate cand)
            {
                if (!Pro2ProtocolConstants.IsJoyCon2(cand.DeviceKind)) return;
                string label = Pro2ProtocolConstants.GetDefaultDisplayName(cand.DeviceKind);
                Dispatcher.BeginInvoke(() =>
                {
                    if (_scanningBle && ReferenceEquals(_scanCts, scanCts) && !scanCts.IsCancellationRequested)
                    {
                        _liveScanSubtitle = UiText.FormatScanningFoundCompanion(label);
                        StatusSubtitleText.Text = _liveScanSubtitle;
                    }
                });
            }

            ControllerKind? preferredControllerKind = _selection.PreferredKind;

            Task<IReadOnlyList<BleScanCandidate>> bleTask = _service.ScanBleAsync(
                scanDuration,
                ct: scanCts.Token,
                stopEarlyOnExactMatch: true,
                onCandidateFound: OnLiveBleCandidate,
                softStopToken: bleSoftStopCts.Token,
                preferredControllerKind: preferredControllerKind);
            Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> btTask =
                preferredControllerKind is null or ControllerKind.Switch1Pro
                    ? ScanUnpairedPro1SafeAsync(scanDuration, btScanCts.Token)
                    : Task.FromResult<IReadOnlyList<ClassicBluetoothPro1Candidate>>([]);

            // A manual scan only enumerates HID metadata. Connect validates the selected device later.
            BridgeControllerService.WirelessScanRaceResult race =
                await BridgeControllerService.AwaitWirelessScanRaceAsync(
                    pro1HidTask: Task.FromResult<Gamepadly.Desktop.Core.Transport.IControllerTransport?>(null),
                    bleScanTask: bleTask,
                    classicBtTask: btTask,
                    pro1HidCts: pro1HidCts,
                    bleSoftStopCts: bleSoftStopCts,
                    btScanCts: btScanCts,
                    preferredControllerKind: preferredControllerKind,
                    log: null,
                    ct: scanCts.Token);

            scanCts.Token.ThrowIfCancellationRequested();
            var detectedPro1 = _service.GetConnectedPro1Devices();
            if (!ReferenceEquals(_scanCts, scanCts) ||
                _selection.ResolveScan(preferredControllerKind, race, detectedPro1, _settings.ConnectionMode, scanCts.Token) is not { } choice)
            {
                return;
            }

            _detectedPro1Devices = detectedPro1;
            _lastUnpairedPro1Candidates = race.ClassicBtCandidates.Count > 0 ? race.ClassicBtCandidates : null;
            _lastBleCandidates = race.BleCandidates.Count > 0 ? race.BleCandidates : null;
            _lastBleScanCompletedTicks = _lastBleCandidates is null ? 0 : Stopwatch.GetTimestamp();

            // Persist a device only on a user selection or a successful connection.
            RebuildDeviceList(
                _lastBleCandidates,
                selectedBleAddress: choice.BleAddress,
                selectedJoyCon2Key: choice.JoyCon2Key,
                preserveUserChoice: true);
            if (choice.RequiresSyncSelection && BleDeviceCombo.SelectedIndex == 0)
            {
                _localErrorMessage = UiText.Pro1RePairSelectionRequired;
            }
            else if (!choice.Found && race.BleError is { } bleError)
            {
                _localErrorReason = (bleError as BleScanException)?.Reason;
                _localErrorMessage = bleError.Message;
            }
            else if (!choice.Found)
            {
                _localScanNotFound = true;
            }
        }
        catch (OperationCanceledException)
        {
            // Connect, a different model, or shutdown superseded this scan.
        }
        catch (Exception ex)
        {
            if (!scanCts.IsCancellationRequested)
            {
                _localErrorReason = (ex as BleScanException)?.Reason;
                _localErrorMessage = ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(_scanCts, scanCts))
            {
                _scanCts = null;
            }
            scanCts.Dispose();
            _scanningBle = false;
            _liveScanSubtitle = null;
            if (!_allowClose)
            {
                ScanButton.Content = UiText.BtnScan;
                RefreshFromService();
            }
        }
    }

    private async Task<IReadOnlyList<ClassicBluetoothPro1Candidate>> ScanUnpairedPro1SafeAsync(
        TimeSpan duration,
        CancellationToken ct)
    {
        try
        {
            return await _service.ScanUnpairedPro1BluetoothAsync(duration, ct, stopEarlyOnMatch: true);
        }
        catch
        {
            return [];
        }
    }

    private void OnModeChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing || _scanningBle) return;
        ClearLocalError();
        ConnectionModePreference mode = ModeBleRadio.IsChecked == true
            ? ConnectionModePreference.Ble
            : ModeUsbRadio.IsChecked == true && _selectedGuideModel != PairingControllerModel.JoyCon2
                ? ConnectionModePreference.Usb
                : ConnectionModePreference.Auto;

        _detectedUsbDevices = _service.GetConnectedUsbDevices();
        _detectedPro1Devices = _service.GetConnectedPro1Devices();

        _settings = _settings with { ConnectionMode = mode };
        RebuildDeviceListPreservingSelection();
        SaveSettingsSafe();
        RefreshFromService();
    }

    private async void OnOutputProfileSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (OutputProfileCombo.SelectedItem is not OutputProfileChoice choice) return;

        BridgeStatusSnapshot snap = _screenshotConnectedPreview ?? _service.GetSnapshot();
        bool isConnected = snap.Lifecycle == BridgeLifecycleState.Connected;

        _settings = _settings with { OutputProfile = choice.Profile };
        SaveSettingsSafe();

        if (!isConnected || _switchingOutputProfile || snap.ActiveOutputProfile == choice.Profile)
        {
            RefreshFromService();
            return;
        }

        ClearLocalError();
        _switchingOutputProfile = true;
        RefreshFromService();

        try
        {
            bool switched = await _service.SwitchOutputProfileAsync(
                choice.Profile,
                allowPro1ToPro1: true,
                checkAntiCheat: _settings.AntiCheatAutoPause);
            if (!switched)
            {
                BridgeStatusSnapshot postSnap = _service.GetSnapshot();
                if (postSnap.Lifecycle == BridgeLifecycleState.Connected && postSnap.ActiveOutputProfile.HasValue)
                {
                    _settings = _settings with { OutputProfile = postSnap.ActiveOutputProfile.Value };
                    SaveSettingsSafe();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when disconnecting or exiting during a switch.
        }
        catch (Exception ex)
        {
            _localErrorMessage = ex.Message;
        }
        finally
        {
            _switchingOutputProfile = false;
            RefreshFromService();
        }
    }

    private void OnFaceLayoutSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (FaceLayoutCombo.SelectedItem is not FaceButtonLayoutChoice choice) return;

        _settings = _settings with { FaceButtonLayout = choice.Layout };
        _service.ApplyFaceButtonLayout(choice.Layout);
        SaveSettingsSafe();
    }

    private void OnAntiCheatAutoPauseChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        if (_switchingOutputProfile || _service.Lifecycle is BridgeLifecycleState.Connecting or BridgeLifecycleState.Disconnecting)
        {
            // A queued input event can precede the posted lifecycle refresh.
            _initializing = true;
            try { AntiCheatAutoPauseCheck.IsChecked = _settings.AntiCheatAutoPause; }
            finally { _initializing = false; }
            return;
        }
        _settings = _settings with { AntiCheatAutoPause = AntiCheatAutoPauseCheck.IsChecked == true };
        SaveSettingsSafe();
    }

    private void OnAntiCheatLabelClick(object sender, MouseButtonEventArgs e)
    {
        if (!AntiCheatAutoPauseCheck.IsEnabled) return;
        AntiCheatAutoPauseCheck.IsChecked = AntiCheatAutoPauseCheck.IsChecked != true;
    }

    private void OnAntiCheatInfoClick(object sender, RoutedEventArgs e)
    {
        AntiCheatInfoToolTip.PlacementTarget = AntiCheatInfoButton;
        AntiCheatInfoToolTip.IsOpen = !AntiCheatInfoToolTip.IsOpen;
    }

    private void OnAntiCheatInfoMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (AntiCheatInfoToolTip.IsOpen)
        {
            AntiCheatInfoToolTip.IsOpen = false;
        }
    }

    private void OnLanguageSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (LanguageCombo.SelectedItem is not LanguageChoice choice) return;

        _settings = _settings with { Language = choice.Code };
        SaveSettingsSafe();

        // Explicit in-app selection overrides any launch-time flag and takes effect immediately.
        UiText.SetCliLanguageOverride(null);
        UiText.SetLanguagePreference(choice.Code);
        ApplyLocalizedLabels();
        RebuildLanguageList(selectedCode: choice.Code);
        RebuildOutputAndLayoutLists(_settings.OutputProfile, _settings.FaceButtonLayout);
        RebuildBackButtonLists(_settings.GripLeftTarget, _settings.GripRightTarget);
        RebuildDeviceListPreservingSelection();
        RefreshFromService();
        LanguageChanged?.Invoke();
    }

    private void RebuildDeviceListPreservingSelection(bool afterDisconnect = false)
    {
        if (BleDeviceCombo.SelectedItem is DeviceComboItem currentSel)
        {
            bool connected = _service.Lifecycle == BridgeLifecycleState.Connected;
            RebuildDeviceList(
                _lastBleCandidates,
                selectedBleAddress: currentSel.BleAddress,
                selectedPro1HidPath: connected ? currentSel.Pro1HidPath : null,
                selectedJoyCon2Key: currentSel.JoyCon2Key,
                preserveUserChoice: !connected,
                selectedJoyCon2: afterDisconnect && currentSel.JoyCon2Target is { } displayed
                    ? _selection.JoyCon2AfterDisconnect(displayed, _settings)
                    : currentSel.JoyCon2Target);
            return;
        }

        var (fallbackBle, fallbackJc2) = _settings.ResolveInitialWirelessSelection();
        RebuildDeviceList(
            _lastBleCandidates,
            selectedBleAddress: fallbackBle,
            selectedJoyCon2Key: fallbackJc2);
    }

    private void OnBleDeviceSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (BleDeviceCombo.SelectedItem is DeviceComboItem item)
        {
            ClearLocalError();
            _selection.SelectDevice(item.Pro1HidPath, item.UnpairedPro1, item.BleAddress, item.JoyCon2Target);
            if (_selection.PreferredKind is { } kind)
            {
                SetGuideModel(kind);
            }
            if (item.IsPro1)
            {
                // Preserve saved Switch 2 / Joy-Con 2 remembered addresses while targeting Switch 1 Pro.
                RefreshFromService();
                return;
            }
            if (item.IsJoyCon2)
            {
                BridgeSettings updated = _settings;
                if (!string.IsNullOrWhiteSpace(item.JoyCon2Target?.LeftAddress))
                {
                    updated = updated with { LastJoyCon2LeftAddress = item.JoyCon2Target.LeftAddress };
                }
                if (!string.IsNullOrWhiteSpace(item.JoyCon2Target?.RightAddress))
                {
                    updated = updated with { LastJoyCon2RightAddress = item.JoyCon2Target.RightAddress };
                }

                string? prefKey = BridgeSettings.NormalizePreferredWirelessDevice(item.JoyCon2Key) ??
                                  (!string.IsNullOrWhiteSpace(item.JoyCon2Target?.LeftAddress) && !string.IsNullOrWhiteSpace(item.JoyCon2Target?.RightAddress)
                                      ? BridgeSettings.PreferredTargetJoyCon2Pair
                                      : !string.IsNullOrWhiteSpace(item.JoyCon2Target?.LeftAddress)
                                          ? BridgeSettings.PreferredTargetJoyCon2Left
                                          : BridgeSettings.PreferredTargetJoyCon2Right);
                _settings = updated with { LastPreferredWirelessDevice = prefKey };
                SaveSettingsSafe();
            }
            else if (!string.IsNullOrWhiteSpace(item.BleAddress))
            {
                _settings = _settings with
                {
                    LastBleAddress = item.BleAddress,
                    LastBleName = item.DeviceName,
                    LastPreferredWirelessDevice = BridgeSettings.PreferredTargetPro2
                };
                SaveSettingsSafe();
            }
            else
            {
                // User explicitly chose "Auto-discover nearby": clear all remembered wireless MACs
                // (both Switch 2 Pro and Joy-Con 2) so old addresses can be forgotten cleanly.
                _settings = _settings.ClearRememberedWirelessDevices();
                SaveSettingsSafe();
                RebuildDeviceList(_lastBleCandidates);
            }

            RefreshFromService();
        }
    }

    private void OnBackButtonsDisclosureChanged(object sender, RoutedEventArgs e)
    {
        bool expanded = BackButtonsDisclosureToggle.IsChecked == true;
        BackButtonsBodyPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        BackButtonsChevronRotate.Angle = expanded ? 180 : 0;
    }

    private void UpdateBackButtonsSummary()
    {
        BackButtonMapping mapping = _settings.GetBackButtonMapping();
        BackButtonsSummaryText.Text = UiText.BackButtonsSummary(mapping);
        BackButtonsSummaryText.Foreground = (WpfBrush)FindResource(mapping.IsActive ? "InkPrimary" : "InkSecondary");
        BackButtonsSummaryText.FontWeight = mapping.IsActive ? FontWeights.SemiBold : FontWeights.Normal;
        ClearBackButtonsButton.IsEnabled = mapping.IsActive;
    }

    private void OnBackButtonSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_initializing) return;

        BackButtonTarget leftTarget = (GripLeftCombo.SelectedItem as BackButtonChoice)?.Target ?? BackButtonTarget.None;
        BackButtonTarget rightTarget = (GripRightCombo.SelectedItem as BackButtonChoice)?.Target ?? BackButtonTarget.None;
        if (leftTarget == _settings.GripLeftTarget && rightTarget == _settings.GripRightTarget)
        {
            return;
        }

        _settings = _settings with
        {
            GripLeftTarget = leftTarget,
            GripRightTarget = rightTarget
        };
        UpdateBackButtonsSummary();
        _service.ApplyBackButtonMapping(_settings.GetBackButtonMapping());
        SaveSettingsSafe();
    }

    private void OnClearBackButtonsClick(object sender, RoutedEventArgs e)
    {
        if (!_settings.GetBackButtonMapping().IsActive)
        {
            return;
        }

        _settings = _settings with
        {
            GripLeftTarget = BackButtonTarget.None,
            GripRightTarget = BackButtonTarget.None
        };
        RebuildBackButtonLists(BackButtonTarget.None, BackButtonTarget.None);
        UpdateBackButtonsSummary();
        _service.ApplyBackButtonMapping(BackButtonMapping.None);
        SaveSettingsSafe();
    }

    private void OnTuningDisclosureChanged(object sender, RoutedEventArgs e)
    {
        bool expanded = TuningDisclosureToggle.IsChecked == true;
        TuningBodyPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        TuningChevronRotate.Angle = expanded ? 180 : 0;
    }

    private void UpdateTuningSummary()
    {
        double deadzone = Math.Round(_settings.StickDeadzonePercent);
        double rumblePct = Math.Clamp(Math.Round(_settings.RumbleGain * 100.0), 0, 150);
        TuningSummaryText.Text = UiText.TuningSummary(deadzone, rumblePct);
    }

    private void OnTuningSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;

        double deadzone = Math.Round(DeadzoneSlider.Value);
        double rumblePct = Math.Round(RumbleSlider.Value);
        double mousePct = Math.Round(JoyCon2MouseSpeedSlider.Value);
        DeadzoneValueText.Text = $"{deadzone:F0}%";
        RumbleValueText.Text = $"{rumblePct:F0}%";
        JoyCon2MouseSpeedValueText.Text = $"{mousePct:F0}%";

        _settings = _settings with
        {
            StickDeadzonePercent = deadzone,
            RumbleGain = rumblePct / 100.0,
            JoyCon2MouseSensitivity = mousePct / 100.0
        };
        UpdateTuningSummary();
        _service.ApplyTuning(_settings.StickDeadzonePercent, _settings.RumbleGain);
        _service.ApplyJoyCon2Options(_settings.JoyCon2OpticalMouseEnabled, _settings.JoyCon2MouseSensitivity, _settings.JoyCon2SingleSideHorizontal);
        ScheduleSettingsSave();
        RefreshFromService();
    }

    private void OnJoyCon2OptionsChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        bool opticalMouse = JoyCon2OpticalMouseCheck.IsChecked == true;
        bool sideways = JoyCon2SidewaysCheck.IsChecked == true;
        _settings = _settings with
        {
            JoyCon2OpticalMouseEnabled = opticalMouse,
            JoyCon2SingleSideHorizontal = sideways
        };
        _service.ApplyJoyCon2Options(opticalMouse, _settings.JoyCon2MouseSensitivity, sideways);
        SaveSettingsSafe();
        RefreshFromService();
    }

    private void OnJoyCon2OpticalMouseLabelClick(object sender, MouseButtonEventArgs e)
    {
        JoyCon2OpticalMouseCheck.IsChecked = JoyCon2OpticalMouseCheck.IsChecked != true;
    }

    private void OnJoyCon2SidewaysLabelClick(object sender, MouseButtonEventArgs e)
    {
        JoyCon2SidewaysCheck.IsChecked = JoyCon2SidewaysCheck.IsChecked != true;
    }

    private void OnResetCenterClick(object sender, RoutedEventArgs e) => _service.RecalibrateStickCenter();

    private void OnResetGyroClick(object sender, RoutedEventArgs e) => _service.RecalibrateGyro();

    private void OnResetTuningDefaultsClick(object sender, RoutedEventArgs e)
    {
        const double defaultDeadzone = StickDeadzoneConfig.DefaultPercent;
        const double defaultRumbleGain = 1.0;
        const double defaultMouseSensitivity = JoyCon2OpticalMouseEngine.DefaultSensitivity;

        bool prevInit = _initializing;
        _initializing = true;
        try
        {
            DeadzoneSlider.Value = defaultDeadzone;
            RumbleSlider.Value = defaultRumbleGain * 100.0;
            JoyCon2MouseSpeedSlider.Value = defaultMouseSensitivity * 100.0;
            DeadzoneValueText.Text = $"{defaultDeadzone:F0}%";
            RumbleValueText.Text = $"{defaultRumbleGain * 100.0:F0}%";
            JoyCon2MouseSpeedValueText.Text = $"{defaultMouseSensitivity * 100.0:F0}%";
        }
        finally
        {
            _initializing = prevInit;
        }

        _settings = _settings with
        {
            StickDeadzonePercent = defaultDeadzone,
            RumbleGain = defaultRumbleGain,
            JoyCon2MouseSensitivity = defaultMouseSensitivity
        };
        UpdateTuningSummary();
        _service.ApplyTuning(defaultDeadzone, defaultRumbleGain);
        _service.ApplyJoyCon2Options(_settings.JoyCon2OpticalMouseEnabled, defaultMouseSensitivity, _settings.JoyCon2SingleSideHorizontal);
        _service.RecalibrateStickCenter();
        _service.RecalibrateGyro();
        SaveSettingsSafe();
        RefreshFromService();
    }

    private async void OnDriverActionClick(object sender, RoutedEventArgs e)
    {
        if (_installingDriver) return;

        try
        {
            if (_driverInstalled)
            {
                await _service.RefreshDriverStatusAsync();
                return;
            }

            _installingDriver = true;
            DriverActionButton.IsEnabled = false;
            DriverActionButton.Content = UiText.DriverDownloading(0);
            ErrorBanner.Visibility = Visibility.Collapsed;

            var progress = new Progress<(string Stage, int? Percent)>(p =>
            {
                DriverActionButton.Content = p.Stage switch
                {
                    "downloading" => UiText.DriverDownloading(p.Percent),
                    "verifying" => UiText.DriverVerifying,
                    "installing" => UiText.DriverInstalling,
                    _ => UiText.BtnInstallDriver
                };
            });

            DriverInstallResult result = await UsbipDriverInstaller.DownloadAndInstallAsync(progress);
            await _service.RefreshDriverStatusAsync();

            switch (result.Outcome)
            {
                case DriverInstallOutcome.InstalledReady:
                    break;

                case DriverInstallOutcome.RebootRequired:
                    System.Windows.MessageBox.Show(
                        this,
                        UiText.DriverRebootNotice,
                        UiText.AppTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    break;

                case DriverInstallOutcome.UserCancelled:
                    break;

                case DriverInstallOutcome.Failed:
                    ErrorBannerText.Text = result.ErrorMessage ?? "Driver installation failed.";
                    ErrorBanner.Visibility = Visibility.Visible;
                    break;
            }
        }
        catch (Exception ex)
        {
            ErrorBannerText.Text = ex.Message;
            ErrorBanner.Visibility = Visibility.Visible;
        }
        finally
        {
            _installingDriver = false;
            RefreshFromService();
        }
    }

    private void OnStartWithWindowsChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        bool startWithWin = StartWithWindowsCheck.IsChecked == true;
        try
        {
            StartupRegistration.SetEnabled(startWithWin);
            SettingsErrorBanner.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            SettingsErrorBannerText.Text = ex.Message;
            SettingsErrorBanner.Visibility = Visibility.Visible;
        }

        _settings = _settings with { StartWithWindows = startWithWin };
        SaveSettingsSafe();
    }

    private void OnAutoCheckUpdatesChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        bool autoCheckUpdates = AutoCheckUpdatesCheck.IsChecked == true;
        bool autoCheckJustEnabled = autoCheckUpdates && !_settings.CheckUpdatesOnLaunch;

        _settings = _settings with { CheckUpdatesOnLaunch = autoCheckUpdates };
        SaveSettingsSafe();
        SyncAutoUpdateTimer();

        if (autoCheckJustEnabled && _availableRelease is null)
        {
            _ = CheckForUpdatesSilentlyAsync(initialDelay: TimeSpan.Zero);
        }
    }

    private void OnOnlineTestClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(UiText.OnlineTestUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ErrorBannerText.Text = ex.Message;
            ErrorBanner.Visibility = Visibility.Visible;
        }
    }

    private async void OnQuitAppClick(object sender, RoutedEventArgs e)
    {
        QuitAppButton.IsEnabled = false;
        try
        {
            await _requestExitAsync();
        }
        catch
        {
            QuitAppButton.IsEnabled = true;
        }
    }

    private void OnBleDeviceConnected(string address, string name)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_allowClose || _selection.PreferredKind is ControllerKind.Switch1Pro or ControllerKind.JoyCon2Pair) return;
            _settings = _settings with
            {
                LastBleAddress = address,
                LastBleName = name,
                LastPreferredWirelessDevice = BridgeSettings.PreferredTargetPro2
            };
            SaveSettingsSafe();
            RebuildDeviceList(_lastBleCandidates, selectedBleAddress: address);
        });
    }

    private void OnJoyCon2Connected(string? leftAddress, string? rightAddress)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_allowClose || _selection.PreferredKind is ControllerKind.Switch1Pro or ControllerKind.Switch2Pro) return;
            DeviceComboItem? currentSel = BleDeviceCombo.SelectedItem as DeviceComboItem;
            BridgeSettings updated = _settings;
            if (!string.IsNullOrWhiteSpace(leftAddress))
            {
                updated = updated with { LastJoyCon2LeftAddress = leftAddress };
            }
            if (!string.IsNullOrWhiteSpace(rightAddress))
            {
                updated = updated with { LastJoyCon2RightAddress = rightAddress };
            }

            string? jc2Key = BridgeSettings.ResolveJoyCon2SelectionAfterMembershipUpdate(
                currentSel?.JoyCon2Key ?? updated.LastPreferredWirelessDevice,
                leftAddress,
                rightAddress,
                updated.LastJoyCon2LeftAddress,
                updated.LastJoyCon2RightAddress);

            if (!string.IsNullOrWhiteSpace(jc2Key))
            {
                updated = updated with { LastPreferredWirelessDevice = jc2Key };
            }

            if (!Equals(updated, _settings))
            {
                _settings = updated;
                SaveSettingsSafe();
            }

            var connected = leftAddress is not null || rightAddress is not null
                ? new JoyCon2ConnectTarget(leftAddress, rightAddress)
                : null;
            RebuildDeviceList(_lastBleCandidates, selectedJoyCon2Key: jc2Key, selectedJoyCon2: connected);
        });
    }

    private void ScheduleSettingsSave()
    {
        _settingsDirty = true;
        _saveDebounceTimer.Stop();
        _saveDebounceTimer.Start();
    }

    private void FlushSettingsSafe()
    {
        if (!_settingsDirty) return;
        _settingsDirty = false;
        SaveSettingsSafe();
    }

    private void SetStatusDotBrush(WpfBrush brush)
    {
        StatusDot.Fill = brush;
        StatusDotHalo.Fill = brush;
    }

    private void SaveSettingsSafe()
    {
        try
        {
            _settingsDirty = false;
            BridgeSettingsStore.Save(_settings, _settingsPath);
        }
        catch { /* non-fatal */ }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DwmMargins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref DwmMargins margins);
}
