using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Windows.Driver;
using Gamepadly.Desktop.Windows.Runtime;
using Gamepadly.Desktop.Windows.Service;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Windows.Transport;
using WpfBrush = System.Windows.Media.Brush;

namespace Gamepadly.Desktop.App;

public partial class MainWindow : Window
{
    private sealed record BleComboItem(string? Address, string? DeviceName, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly BridgeControllerService _service;
    private readonly string _settingsPath;
    private readonly bool _isPortable;
    private readonly Func<Task> _requestExitAsync;
    private readonly Func<Action, Task> _requestExitForUpdateAsync;
    private readonly DispatcherTimer _telemetryTimer;
    private readonly DispatcherTimer _saveDebounceTimer;

    private BridgeSettings _settings;
    private CancellationTokenSource? _connectCts;
    private AppReleaseInfo? _availableRelease;
    private IReadOnlyList<BleScanCandidate>? _lastBleCandidates;
    private IReadOnlyList<PhysicalPro2UsbDevice> _detectedUsbDevices = [];
    private BridgeLifecycleState _lastLifecycle = BridgeLifecycleState.Disconnected;
    private bool _initializing = true;
    private bool _allowClose;
    private bool _driverInstalled;
    private bool _installingDriver;
    private bool _checkingOrUpdating;
    private bool _scanningBle;
    private bool _settingsDirty;

    public event Action<AppReleaseInfo?>? UpdateAvailabilityChanged;
    public event Action? LanguageChanged;

    public MainWindow(
        BridgeControllerService service,
        BridgeSettings initialSettings,
        string settingsPath,
        bool isPortable,
        Func<Task> requestExitAsync,
        Func<Action, Task> requestExitForUpdateAsync)
    {
        InitializeComponent();

        _service = service;
        _settings = initialSettings.Sanitize();
        _settingsPath = settingsPath;
        _isPortable = isPortable;
        _requestExitAsync = requestExitAsync;
        _requestExitForUpdateAsync = requestExitForUpdateAsync;

        Icon = AppIconFactory.CreateWindowIcon();
        string displayVersion = GetDisplayVersion();
        VersionBadgeText.Text = displayVersion;
        UpdateBadgeText.Text = displayVersion;
        _detectedUsbDevices = _service.GetConnectedUsbDevices();
        ApplyLocalizedLabels();
        PopulateInitialControls();

        _service.StateChanged += () => Dispatcher.BeginInvoke(RefreshFromService);
        _service.BleDeviceConnected += OnBleDeviceConnected;

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _telemetryTimer.Tick += (_, _) =>
        {
            if (IsVisible && _service.Lifecycle == BridgeLifecycleState.Connected)
            {
                RefreshFromService();
            }
        };
        _telemetryTimer.Start();

        _saveDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _saveDebounceTimer.Tick += (_, _) =>
        {
            _saveDebounceTimer.Stop();
            FlushSettingsSafe();
        };

        _initializing = false;
        RefreshFromService();
    }

    public void AllowClose() => _allowClose = true;

    private static string GetDisplayVersion()
    {
        string? infoVersion = typeof(MainWindow).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            string clean = infoVersion.Split('+')[0].Trim();
            if (clean.Length > 0)
            {
                return clean.StartsWith('v') ? clean : $"v{clean}";
            }
        }

        Version? v = typeof(MainWindow).Assembly.GetName().Version;
        return v is not null ? $"v{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "v0.1.0";
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            FlushSettingsSafe();
            // Hide cleanly to the single tray icon instead of terminating the active bridge.
            e.Cancel = true;
            Hide();
            return;
        }

        _saveDebounceTimer.Stop();
        FlushSettingsSafe();
        _telemetryTimer.Stop();
        _connectCts?.Cancel();
        base.OnClosing(e);
    }

    private void ApplyLocalizedLabels()
    {
        FontFamily = new System.Windows.Media.FontFamily(UiText.PreferredFontFamily);
        Title = UiText.AppTitle;
        MetricBatteryLabel.Text = UiText.MetricBattery;
        MetricRateLabel.Text = UiText.MetricRate;
        MetricVirtualLabel.Text = UiText.MetricVirtual;
        MetricGyroLabel.Text = UiText.MetricGyro;

        SectionConnectionLabel.Text = UiText.SectionConnection;
        ModeAutoRadio.Content = UiText.ModeAuto;
        ModeBleRadio.Content = UiText.ModeBle;
        ModeUsbRadio.Content = UiText.ModeUsb;
        WirelessDeviceLabel.Text = UiText.WirelessDeviceLabel;
        if (!_scanningBle)
        {
            ScanButton.Content = UiText.BtnScan;
        }

        SectionTuningLabel.Text = UiText.SectionTuning;
        DeadzoneLabel.Text = UiText.StickDeadzoneLabel;
        RumbleLabel.Text = UiText.RumbleGainLabel;
        ResetCenterButton.Content = UiText.BtnResetCenter;
        ResetGyroButton.Content = UiText.BtnResetGyro;
        UpdateTuningSummary();

        SectionSystemLabel.Text = UiText.SectionSystem;
        DriverLabel.Text = UiText.DriverLabel;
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
        AutoConnectCheck.Content = UiText.AutoConnectLabel;
        OnlineTestButtonText.Text = UiText.OnlineTestLabel;
        QuitAppButton.Content = UiText.TrayQuit;
    }

    private void PopulateInitialControls()
    {
        ModeAutoRadio.IsChecked = _settings.ConnectionMode == ConnectionModePreference.Auto;
        ModeBleRadio.IsChecked = _settings.ConnectionMode == ConnectionModePreference.Ble;
        ModeUsbRadio.IsChecked = _settings.ConnectionMode == ConnectionModePreference.Usb;

        RebuildBleDeviceList(_lastBleCandidates, selectedAddress: _settings.LastBleAddress);
        RebuildLanguageList(selectedCode: _settings.Language);

        DeadzoneSlider.Value = _settings.StickDeadzonePercent;
        DeadzoneValueText.Text = $"{_settings.StickDeadzonePercent:F0}%";

        double rumblePct = Math.Clamp(Math.Round(_settings.RumbleGain * 100.0), 0, 150);
        RumbleSlider.Value = rumblePct;
        RumbleValueText.Text = $"{rumblePct:F0}%";
        UpdateTuningSummary();

        StartWithWindowsCheck.IsChecked = StartupRegistration.IsEnabled();
        AutoConnectCheck.IsChecked = _settings.AutoConnectOnLaunch;

        _service.ApplyTuning(_settings.StickDeadzonePercent, _settings.RumbleGain);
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

    private void RebuildBleDeviceList(IReadOnlyList<BleScanCandidate>? candidates = null, string? selectedAddress = null)
    {
        var items = new List<BleComboItem> { new(null, null, UiText.NoDeviceRemembered) };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(_settings.LastBleAddress))
        {
            string devName = string.IsNullOrWhiteSpace(_settings.LastBleName) ? "Switch 2 Pro" : _settings.LastBleName;
            string label = $"{devName} ({_settings.LastBleAddress})";
            items.Add(new BleComboItem(_settings.LastBleAddress, devName, label));
            seen.Add(_settings.LastBleAddress);
        }

        if (candidates is not null)
        {
            foreach (BleScanCandidate c in candidates)
            {
                if (seen.Add(c.FormattedAddress))
                {
                    items.Add(new BleComboItem(c.FormattedAddress, c.Name, $"{c.Name} ({c.FormattedAddress}) · {c.Rssi} dBm"));
                }
            }
        }

        bool prevInit = _initializing;
        _initializing = true;
        try
        {
            BleDeviceCombo.ItemsSource = items;
            int idx = string.IsNullOrWhiteSpace(selectedAddress)
                ? 0
                : items.FindIndex(i => string.Equals(i.Address, selectedAddress, StringComparison.OrdinalIgnoreCase));
            BleDeviceCombo.SelectedIndex = idx >= 0 ? idx : 0;
        }
        finally
        {
            _initializing = prevInit;
        }
    }

    public void RefreshFromService()
    {
        BridgeStatusSnapshot snap = _service.GetSnapshot();
        if (snap.Lifecycle != _lastLifecycle)
        {
            bool wasActive = _lastLifecycle is BridgeLifecycleState.Connected or BridgeLifecycleState.Connecting or BridgeLifecycleState.Disconnecting;
            bool nowInactive = snap.Lifecycle is BridgeLifecycleState.Disconnected or BridgeLifecycleState.Error;
            _lastLifecycle = snap.Lifecycle;
            if (wasActive && nowInactive)
            {
                _detectedUsbDevices = _service.GetConnectedUsbDevices();
            }
        }
        _driverInstalled = snap.DriverInstalled;

        switch (snap.Lifecycle)
        {
            case BridgeLifecycleState.Connected:
                StatusDot.Fill = (WpfBrush)FindResource("SuccessDot");
                StatusTitleText.Text = UiText.Connected;
                StatusSubtitleText.Text = snap.DeviceDescription ?? snap.TransportName ?? UiText.Connected;
                PrimaryActionButton.Content = UiText.BtnDisconnect;
                PrimaryActionButton.Style = (Style)FindResource("DangerSoftButtonStyle");
                PrimaryActionButton.IsEnabled = true;
                break;

            case BridgeLifecycleState.Connecting:
                StatusDot.Fill = (WpfBrush)FindResource("WarnDot");
                StatusTitleText.Text = UiText.Connecting;
                StatusSubtitleText.Text = string.IsNullOrWhiteSpace(snap.StatusDetail) ? UiText.Connecting : snap.StatusDetail;
                PrimaryActionButton.Content = UiText.BtnCancel;
                PrimaryActionButton.Style = (Style)FindResource("SecondaryButtonStyle");
                PrimaryActionButton.IsEnabled = true;
                break;

            case BridgeLifecycleState.Disconnecting:
                StatusDot.Fill = (WpfBrush)FindResource("WarnDot");
                StatusTitleText.Text = UiText.Disconnecting;
                StatusSubtitleText.Text = UiText.Disconnecting;
                PrimaryActionButton.Content = UiText.Disconnecting;
                PrimaryActionButton.Style = (Style)FindResource("SecondaryButtonStyle");
                PrimaryActionButton.IsEnabled = false;
                break;

            case BridgeLifecycleState.Error:
                StatusDot.Fill = (WpfBrush)FindResource("DangerInk");
                StatusTitleText.Text = UiText.ErrorTitle;
                StatusSubtitleText.Text = UiText.ReadyHint;
                PrimaryActionButton.Content = UiText.BtnConnect;
                PrimaryActionButton.Style = (Style)FindResource("PrimaryButtonStyle");
                PrimaryActionButton.IsEnabled = true;
                break;

            default:
                StatusDot.Fill = (WpfBrush)FindResource("InkMuted");
                StatusTitleText.Text = UiText.Disconnected;
                StatusSubtitleText.Text = UiText.ReadyHint;
                PrimaryActionButton.Content = UiText.BtnConnect;
                PrimaryActionButton.Style = (Style)FindResource("PrimaryButtonStyle");
                PrimaryActionButton.IsEnabled = true;
                break;
        }

        // Telemetry metrics
        if (snap.Lifecycle == BridgeLifecycleState.Connected)
        {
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

            MetricRateValue.Text = snap.InputRateHz >= 1 ? $"{snap.InputRateHz:F0} Hz" : "—";
            MetricVirtualValue.Text = snap.VirtualVhciPort.HasValue
                ? $"Pro 1 #{snap.VirtualVhciPort.Value}"
                : $"Pro 1 · 0x{snap.VirtualReportMode:X2}";
            MetricGyroValue.Text = snap.ImuEnabled ? UiText.GyroOn : UiText.GyroIdle;
        }
        else
        {
            MetricBatteryValue.Text = "—";
            MetricRateValue.Text = "—";
            MetricVirtualValue.Text = "—";
            MetricGyroValue.Text = "—";
        }

        // Error banner
        if (!string.IsNullOrWhiteSpace(snap.ErrorMessage))
        {
            ErrorBannerText.Text = snap.ErrorMessage;
            ErrorBanner.Visibility = Visibility.Visible;
        }
        else if (snap.Lifecycle != BridgeLifecycleState.Error)
        {
            ErrorBanner.Visibility = Visibility.Collapsed;
        }

        // Driver badge
        if (snap.DriverInstalled)
        {
            DriverBadge.Background = (WpfBrush)FindResource("SuccessBg");
            DriverBadgeText.Foreground = (WpfBrush)FindResource("SuccessInk");
            DriverBadgeText.Text = string.IsNullOrWhiteSpace(snap.DriverVersion)
                ? UiText.DriverReady
                : $"{UiText.DriverReady} ({snap.DriverVersion})";
            if (!_installingDriver)
            {
                DriverActionButton.Style = (Style)FindResource("SecondaryButtonStyle");
                DriverActionButton.Content = UiText.BtnRefresh;
                DriverActionButton.IsEnabled = true;
            }
        }
        else
        {
            DriverBadge.Background = (WpfBrush)FindResource("WarnBg");
            DriverBadgeText.Foreground = (WpfBrush)FindResource("WarnInk");
            DriverBadgeText.Text = UiText.DriverMissing;
            if (!_installingDriver)
            {
                DriverActionButton.Style = (Style)FindResource("PrimaryButtonStyle");
                DriverActionButton.Content = UiText.BtnInstallDriver;
                DriverActionButton.IsEnabled = true;
            }
        }

        bool editable = snap.Lifecycle is BridgeLifecycleState.Disconnected or BridgeLifecycleState.Error;
        bool isConnected = snap.Lifecycle == BridgeLifecycleState.Connected;
        OnlineTestButton.Visibility = isConnected ? Visibility.Visible : Visibility.Collapsed;
        bool isConnectedUsb = isConnected &&
                              snap.TransportName?.Contains("USB", StringComparison.OrdinalIgnoreCase) == true;
        bool isConnectedBle = isConnected && !isConnectedUsb;
        bool showWiredRow = isConnectedUsb || (!isConnectedBle && _settings.ConnectionMode == ConnectionModePreference.Usb);

        ModeAutoRadio.IsEnabled = editable;
        ModeBleRadio.IsEnabled = editable;
        ModeUsbRadio.IsEnabled = editable;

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
                if (_detectedUsbDevices.Count > 0)
                {
                    WiredDeviceText.Text = $"{_detectedUsbDevices[0].ProductName} (USB-C)";
                    WiredDeviceText.Foreground = (WpfBrush)FindResource("InkPrimary");
                }
                else
                {
                    WiredDeviceText.Text = UiText.NoUsbDeviceDetected;
                    WiredDeviceText.Foreground = (WpfBrush)FindResource("InkMuted");
                }
                WiredDeviceBox.Opacity = 1.0;
            }

            ScanButton.Content = UiText.BtnRefresh;
            ScanButton.IsEnabled = editable;
        }
        else
        {
            WirelessDeviceLabel.Text = UiText.WirelessDeviceLabel;
            WiredDeviceBox.Visibility = Visibility.Collapsed;
            BleDeviceCombo.Visibility = Visibility.Visible;
            BleDeviceCombo.IsEnabled = editable;
            if (!_scanningBle)
            {
                ScanButton.Content = UiText.BtnScan;
            }
            ScanButton.IsEnabled = editable && !_scanningBle;
        }
    }

    public async Task TriggerConnectAsync()
    {
        ErrorBanner.Visibility = Visibility.Collapsed;
        _connectCts?.Cancel();
        _connectCts?.Dispose();
        _connectCts = new CancellationTokenSource();

        string? selectedAddr = (BleDeviceCombo.SelectedItem as BleComboItem)?.Address;
        await _service.ConnectAsync(_settings, explicitBleAddress: selectedAddr, _connectCts.Token);
    }

    public async Task TriggerDisconnectAsync()
    {
        _connectCts?.Cancel();
        await _service.DisconnectAsync();
    }

    public async Task CheckForUpdatesSilentlyAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            if (_checkingOrUpdating || _allowClose) return;

            AppUpdateCheckResult res = await AppUpdateManager.CheckForUpdateAsync(AppUpdateManager.GetCurrentAppVersion());
            if (res.Success && res.UpdateAvailable && res.Release is not null)
            {
                SetAvailableRelease(res.Release);
            }
        }
        catch { /* silent startup check never surfaces network errors */ }
    }

    public Task TriggerUpdateActionAsync() => ExecuteUpdateActionAsync();

    private void SetAvailableRelease(AppReleaseInfo? release)
    {
        _availableRelease = release;
        if (release is not null)
        {
            UpdateBadge.Background = (WpfBrush)FindResource("BrandBlueSoft");
            UpdateBadgeText.Foreground = (WpfBrush)FindResource("BrandBlue");
            UpdateBadgeText.Text = UiText.UpdateAvailableTag(release.Version);
            UpdateActionButton.Style = (Style)FindResource("PrimaryButtonStyle");
            UpdateActionButton.Content = UiText.BtnUpdateNow;
        }
        else
        {
            UpdateBadge.Background = (WpfBrush)FindResource("SubtleBg");
            UpdateBadgeText.Foreground = (WpfBrush)FindResource("InkSecondary");
            UpdateBadgeText.Text = GetDisplayVersion();
            UpdateActionButton.Style = (Style)FindResource("SecondaryButtonStyle");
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

            // Unpacked dev/dotnet-run builds open the GitHub Release page cleanly instead of self-swapping.
            if (!isInstaller && !isSingleFile)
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
        catch (Exception ex)
        {
            ErrorBannerText.Text = ex.Message;
            ErrorBanner.Visibility = Visibility.Visible;
        }
    }

    private async void OnScanClick(object sender, RoutedEventArgs e)
    {
        if (_settings.ConnectionMode == ConnectionModePreference.Usb)
        {
            ErrorBanner.Visibility = Visibility.Collapsed;
            _detectedUsbDevices = _service.GetConnectedUsbDevices();
            RefreshFromService();
            return;
        }

        if (_scanningBle) return;
        _scanningBle = true;
        ScanButton.IsEnabled = false;
        ScanButton.Content = UiText.BtnScanning;
        ErrorBanner.Visibility = Visibility.Collapsed;

        try
        {
            IReadOnlyList<BleScanCandidate> found = await _service.ScanBleAsync(
                TimeSpan.FromSeconds(10),
                stopEarlyOnExactMatch: true);
            if (found.Count == 0)
            {
                ErrorBannerText.Text = UiText.ScanNotFound;
                ErrorBanner.Visibility = Visibility.Visible;
            }
            else
            {
                _lastBleCandidates = found;
                RebuildBleDeviceList(found, selectedAddress: found[0].FormattedAddress);
                _settings = _settings with
                {
                    LastBleAddress = found[0].FormattedAddress,
                    LastBleName = found[0].Name
                };
                SaveSettingsSafe();
            }
        }
        catch (Exception ex)
        {
            ErrorBannerText.Text = ex.Message;
            ErrorBanner.Visibility = Visibility.Visible;
        }
        finally
        {
            _scanningBle = false;
            ScanButton.Content = UiText.BtnScan;
            RefreshFromService();
        }
    }

    private void OnModeChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        ConnectionModePreference mode = ModeBleRadio.IsChecked == true
            ? ConnectionModePreference.Ble
            : ModeUsbRadio.IsChecked == true
                ? ConnectionModePreference.Usb
                : ConnectionModePreference.Auto;

        if (mode == ConnectionModePreference.Usb)
        {
            _detectedUsbDevices = _service.GetConnectedUsbDevices();
        }

        _settings = _settings with { ConnectionMode = mode };
        SaveSettingsSafe();
        RefreshFromService();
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
        RebuildBleDeviceList(_lastBleCandidates, selectedAddress: _settings.LastBleAddress);
        RefreshFromService();
        LanguageChanged?.Invoke();
    }

    private void OnBleDeviceSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (BleDeviceCombo.SelectedItem is BleComboItem item)
        {
            _settings = _settings with
            {
                LastBleAddress = item.Address,
                LastBleName = item.Address is null ? null : item.DeviceName
            };
            SaveSettingsSafe();
        }
    }

    private void OnTuningDisclosureChanged(object sender, RoutedEventArgs e)
    {
        bool expanded = TuningDisclosureToggle.IsChecked == true;
        TuningBodyPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        TuningSummaryText.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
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
        DeadzoneValueText.Text = $"{deadzone:F0}%";
        RumbleValueText.Text = $"{rumblePct:F0}%";

        _settings = _settings with
        {
            StickDeadzonePercent = deadzone,
            RumbleGain = rumblePct / 100.0
        };
        UpdateTuningSummary();
        _service.ApplyTuning(_settings.StickDeadzonePercent, _settings.RumbleGain);
        ScheduleSettingsSave();
    }

    private void OnResetCenterClick(object sender, RoutedEventArgs e) => _service.RecalibrateStickCenter();

    private void OnResetGyroClick(object sender, RoutedEventArgs e) => _service.RecalibrateGyro();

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

    private void OnSystemToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;

        bool startWithWin = StartWithWindowsCheck.IsChecked == true;
        bool autoConnect = AutoConnectCheck.IsChecked == true;

        try
        {
            StartupRegistration.SetEnabled(startWithWin);
        }
        catch (Exception ex)
        {
            ErrorBannerText.Text = ex.Message;
            ErrorBanner.Visibility = Visibility.Visible;
        }

        _settings = _settings with
        {
            StartWithWindows = startWithWin,
            AutoConnectOnLaunch = autoConnect
        };
        SaveSettingsSafe();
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
            _settings = _settings with { LastBleAddress = address, LastBleName = name };
            SaveSettingsSafe();
            RebuildBleDeviceList(selectedAddress: address);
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

    private void SaveSettingsSafe()
    {
        try
        {
            _settingsDirty = false;
            BridgeSettingsStore.Save(_settings, _settingsPath);
        }
        catch { /* non-fatal */ }
    }
}
