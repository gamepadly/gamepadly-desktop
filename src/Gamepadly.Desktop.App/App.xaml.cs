using Gamepadly.Desktop.Ui.Branding;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.PairingGuide;
using Gamepadly.Desktop.Platform.Runtime;
using Gamepadly.Desktop.Windows.Runtime;
using Gamepadly.Desktop.Windows.Service;
using Gamepadly.Desktop.Windows.Settings;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using WpfApp = System.Windows.Application;

namespace Gamepadly.Desktop.App;

public partial class App : WpfApp
{
#if GAMEPADLY_DEV_BUILD
    internal static bool IsDevBuild => true;
#else
    internal static bool IsDevBuild => false;
#endif

    internal static string AppDisplayName => IsDevBuild ? $"{UiText.AppTitle} [Dev]" : UiText.AppTitle;

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private EventWaitHandle? _shutdownEvent;
    private CancellationTokenSource? _ipcListenerCts;

    private BridgeControllerService? _service;
    private RollingFileLogger? _fileLogger;
    private bool _powerModeSubscribed;
    private bool _userPreferenceSubscribed;
    private bool _lastTrayLightTaskbar;
    private int _lastTrayIconSize;
    private MainWindow? _mainWindow;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ToolStripMenuItem? _trayOpenItem;
    private Forms.ToolStripMenuItem? _trayConnectItem;
    private Forms.ToolStripMenuItem? _trayOnlineTestItem;
    private Forms.ToolStripMenuItem? _trayUpdateItem;
    private Forms.ToolStripMenuItem? _trayQuitItem;
    private AppReleaseInfo? _latestAvailableRelease;
    private System.Drawing.Icon? _idleIcon;
    private System.Drawing.Icon? _connectedIcon;
    private int _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppDeploymentManager.TrySetProcessAppUserModelId(IsDevBuild);
        string? cliLang = GetArgValue(e.Args, "--lang");
        UiText.SetCliLanguageOverride(cliLang);

        string? screenshotPath = GetArgValue(e.Args, "--screenshot");
        bool isScreenshot = !string.IsNullOrWhiteSpace(screenshotPath);

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            if (isScreenshot)
            {
                try
                {
                    File.WriteAllText(screenshotPath + ".err.txt", args.Exception.ToString());
                }
                catch { /* ignored */ }
                Shutdown(1);
                return;
            }
            System.Windows.MessageBox.Show(
                args.Exception.Message,
                UiText.AppTitle,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        };

        string? exportIcoPath = GetArgValue(e.Args, "--export-ico");
        if (!string.IsNullOrWhiteSpace(exportIcoPath))
        {
            AppIconFactory.WriteMultiSizeIco(exportIcoPath);
            Shutdown(0);
            return;
        }

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        int waitPid = int.TryParse(GetArgValue(e.Args, "--wait-pid"), out int parsedPid) ? parsedPid : 0;

        string currentExe = Environment.ProcessPath ?? string.Empty;
        string currentVersion = AppUpdateManager.GetCurrentAppVersion();

        if (!isScreenshot)
        {
            RelocationOutcome relocation = AppDeploymentManager.EnsureCanonicalLocationIfNeeded(
                currentExe,
                currentVersion,
                e.Args,
                skipRelocation: IsDevBuild);

            switch (relocation)
            {
                case RelocationOutcome.ExitCurrentProcess:
                    Shutdown(0);
                    return;

                case RelocationOutcome.AlreadyRunningElevated:
                    System.Windows.MessageBox.Show(
                        UiText.AlreadyRunningElevatedNotice,
                        UiText.AppTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    Shutdown(0);
                    return;

                case RelocationOutcome.RunningInstanceNeedsManualQuit:
                    System.Windows.MessageBox.Show(
                        UiText.UpgradeQuitOldNotice,
                        UiText.AppTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    Shutdown(0);
                    return;
            }

            SingleInstanceStatus instanceStatus = AppDeploymentManager.TryAcquireSingleInstance(out _singleInstanceMutex);
            if (instanceStatus == SingleInstanceStatus.AlreadyRunning)
            {
                AppDeploymentManager.TrySignalActivate();
                Shutdown(0);
                return;
            }
            if (instanceStatus == SingleInstanceStatus.AlreadyRunningElevated)
            {
                System.Windows.MessageBox.Show(
                    UiText.AlreadyRunningElevatedNotice,
                    UiText.AppTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                Shutdown(0);
                return;
            }

            StartIpcListener();
            AppDeploymentManager.CleanupStaleUpdateFilesAsync(currentExe, waitPid);
        }

        bool isPortable = AppDeploymentManager.IsPortableMode(currentExe, e.Args);
        if (!isScreenshot && !isPortable)
        {
            string? launchDir = string.IsNullOrWhiteSpace(currentExe)
                ? AppContext.BaseDirectory
                : Path.GetDirectoryName(currentExe);
            AppDeploymentManager.TryMigrateMisfiledSharedFolderSettings(launchDir, BridgeSettingsStore.StandardFilePath);
        }

        string settingsBaseDir = string.IsNullOrWhiteSpace(currentExe)
            ? AppContext.BaseDirectory
            : Path.GetDirectoryName(currentExe) ?? AppContext.BaseDirectory;
        string settingsPath = BridgeSettingsStore.ResolveDefaultFilePath(settingsBaseDir, forcePortable: isPortable);
        BridgeSettings settings = isScreenshot ? new BridgeSettings() : BridgeSettingsStore.Load(settingsPath);
        UiText.SetLanguagePreference(settings.Language);
        _service = new BridgeControllerService();
        if (!isScreenshot)
        {
            string logPath = RollingFileLogger.ResolveDefaultLogPath(settingsPath);
            _fileLogger = new RollingFileLogger(logPath);
            _service.LogEmitted += _fileLogger.WriteLine;
            _fileLogger.WriteLine($"[APP] Starting Gamepadly Desktop v{currentVersion} (dev={IsDevBuild}, portable={isPortable}, os={Environment.OSVersion.Version})");
        }
        _mainWindow = new MainWindow(
            _service,
            settings,
            settingsPath,
            isPortable,
            RequestExitAsync,
            RequestExitForUpdateAsync,
            isScreenshot);

        if (!isScreenshot)
        {
            SetupTrayIcon();
            _service.StateChanged += () => Dispatcher.BeginInvoke(UpdateTrayState);
            _mainWindow.UpdateAvailabilityChanged += release => Dispatcher.BeginInvoke(() => UpdateTrayReleaseHint(release));
            _mainWindow.UpdateNotificationRequested += release => Dispatcher.BeginInvoke(() => ShowUpdateNotification(release));
            _mainWindow.LanguageChanged += () => Dispatcher.BeginInvoke(RefreshTrayLocalization);
        }

        SessionEnding += (_, _) => HandleSessionEnding();
        if (!isScreenshot)
        {
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            _powerModeSubscribed = true;
        }

        await _service.RefreshDriverStatusAsync();
        _mainWindow.RefreshFromService();
        UpdateTrayState();

        if (isScreenshot)
        {
            bool openSettings = ApplyScreenshotPreviewArgs(e.Args);
            await CaptureScreenshotAndExitAsync(screenshotPath!, openSettings);
            return;
        }

        if (!startMinimized)
        {
            ShowMainWindow();
        }

        if (!IsDevBuild)
        {
            _mainWindow.StartAutoUpdateMonitor();
        }
    }

    private void SetupTrayIcon()
    {
        RefreshTrayIcons(force: true);
        if (!_userPreferenceSubscribed)
        {
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            _userPreferenceSubscribed = true;
        }

        var menu = new Forms.ContextMenuStrip();
        _trayOpenItem = new Forms.ToolStripMenuItem(UiText.TrayOpen, null, (_, _) => ShowMainWindow());
        menu.Items.Add(_trayOpenItem);

        _trayConnectItem = new Forms.ToolStripMenuItem(UiText.BtnConnect, null, (_, _) =>
        {
            Dispatcher.BeginInvoke(async () =>
            {
                if (_mainWindow is null) return;
                if (_service?.Lifecycle is BridgeLifecycleState.Connected or BridgeLifecycleState.Connecting)
                {
                    await _mainWindow.TriggerDisconnectAsync();
                }
                else
                {
                    await _mainWindow.TriggerConnectAsync();
                }
            });
        });
        menu.Items.Add(_trayConnectItem);

        _trayOnlineTestItem = new Forms.ToolStripMenuItem(UiText.OnlineTestLabel, null, (_, _) =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(UiText.OnlineTestUrl)
                {
                    UseShellExecute = true
                });
            }
            catch { /* non-fatal */ }
        })
        {
            Visible = false
        };
        menu.Items.Add(_trayOnlineTestItem);

        _trayUpdateItem = new Forms.ToolStripMenuItem(UiText.TrayCheckUpdate, null, (_, _) =>
        {
            Dispatcher.BeginInvoke(async () =>
            {
                ShowMainWindow();
                if (_mainWindow is not null)
                {
                    await _mainWindow.TriggerUpdateActionAsync();
                }
            });
        });
        menu.Items.Add(_trayUpdateItem);

        menu.Items.Add(new Forms.ToolStripSeparator());
        _trayQuitItem = new Forms.ToolStripMenuItem(UiText.TrayQuit, null, (_, _) => _ = Dispatcher.InvokeAsync(RequestExitAsync));
        menu.Items.Add(_trayQuitItem);

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _idleIcon,
            Text = AppDisplayName,
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(ShowMainWindow);
        // The window stops polling while hidden. Refresh the physical rates on hover.
        long lastHover = 0;
        _trayIcon.MouseMove += (_, _) =>
        {
            long now = Environment.TickCount64;
            if (now - lastHover < 500 || _service?.Lifecycle != BridgeLifecycleState.Connected) return;
            lastHover = now;
            UpdateTrayState();
        };
        _trayIcon.BalloonTipClicked += (_, _) =>
        {
            Dispatcher.BeginInvoke(async () =>
            {
                ShowMainWindow();
                if (_mainWindow is not null && _latestAvailableRelease is not null)
                {
                    await _mainWindow.TriggerUpdateActionAsync();
                }
            });
        };
    }

    private void ShowUpdateNotification(AppReleaseInfo release)
    {
        if (_trayIcon is null || Volatile.Read(ref _exiting) != 0) return;
        try
        {
            _trayIcon.ShowBalloonTip(
                5000,
                UiText.UpdateNotifyTitle(release.Version),
                UiText.UpdateNotifyBody,
                Forms.ToolTipIcon.Info);
        }
        catch { /* non-fatal if shell notification area is unavailable */ }
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (Volatile.Read(ref _exiting) != 0) return;
        if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle))
        {
            return;
        }

        _ = Dispatcher.BeginInvoke(() =>
        {
            try
            {
                RefreshTrayIcons(force: false);
            }
            catch (Exception ex)
            {
                _fileLogger?.WriteLine($"[APP] Non-fatal tray icon refresh error: {ex.Message}");
            }
        });
    }

    private void RefreshTrayIcons(bool force)
    {
        if (Volatile.Read(ref _exiting) != 0) return;
        bool isLight = AppIconFactory.IsLightTaskbar();
        int size = AppIconFactory.GetSystemTrayIconSize();
        if (!force && isLight == _lastTrayLightTaskbar && size == _lastTrayIconSize)
        {
            return;
        }

        System.Drawing.Icon? newIdle = null;
        System.Drawing.Icon? newConnected = null;
        try
        {
            newIdle = AppIconFactory.CreateTrayIcon(connected: false, lightTaskbar: isLight, targetSize: size);
            newConnected = AppIconFactory.CreateTrayIcon(connected: true, lightTaskbar: isLight, targetSize: size);
        }
        catch
        {
            newIdle?.Dispose();
            newConnected?.Dispose();
            throw;
        }

        System.Drawing.Icon? oldIdle = _idleIcon;
        System.Drawing.Icon? oldConnected = _connectedIcon;

        _idleIcon = newIdle;
        _connectedIcon = newConnected;
        _lastTrayLightTaskbar = isLight;
        _lastTrayIconSize = size;

        if (_trayIcon is not null)
        {
            bool isConnected = _service?.GetSnapshot().Lifecycle == BridgeLifecycleState.Connected;
            _trayIcon.Icon = isConnected ? newConnected : newIdle;
        }

        oldIdle?.Dispose();
        oldConnected?.Dispose();
    }

    private void UpdateTrayState()
    {
        if (_trayIcon is null || _service is null) return;

        BridgeStatusSnapshot snap = _service.GetSnapshot();
        bool isConnected = snap.Lifecycle == BridgeLifecycleState.Connected;
        bool isBusy = snap.Lifecycle is BridgeLifecycleState.Connecting or BridgeLifecycleState.Disconnecting;

        System.Drawing.Icon? desiredIcon = isConnected ? _connectedIcon : _idleIcon;
        if (!ReferenceEquals(_trayIcon.Icon, desiredIcon))
        {
            _trayIcon.Icon = desiredIcon;
        }
        string stateText = snap.Lifecycle switch
        {
            BridgeLifecycleState.Connected => $"{AppDisplayName} · {UiText.Connected} ({snap.FormatInputRate()})",
            BridgeLifecycleState.Connecting => $"{AppDisplayName} · {UiText.Connecting}",
            BridgeLifecycleState.Error => $"{AppDisplayName} · {UiText.ErrorTitle}",
            _ => $"{AppDisplayName} · {UiText.Disconnected}"
        };
        string trimmedText = stateText.Length > 63 ? stateText[..63] : stateText;
        if (!string.Equals(_trayIcon.Text, trimmedText, StringComparison.Ordinal))
        {
            _trayIcon.Text = trimmedText;
        }

        if (_trayConnectItem is not null)
        {
            _trayConnectItem.Enabled = !isBusy;
            _trayConnectItem.Text = isConnected ? UiText.BtnDisconnect : UiText.BtnConnect;
        }
        if (_trayOnlineTestItem is not null)
        {
            _trayOnlineTestItem.Visible = isConnected;
        }
    }

    private void UpdateTrayReleaseHint(AppReleaseInfo? release)
    {
        _latestAvailableRelease = release;
        if (_trayUpdateItem is null) return;
        _trayUpdateItem.Text = release is not null
            ? UiText.TrayUpdateAvailable(release.Version)
            : UiText.TrayCheckUpdate;
    }

    private void RefreshTrayLocalization()
    {
        if (_trayOpenItem is not null) _trayOpenItem.Text = UiText.TrayOpen;
        if (_trayOnlineTestItem is not null) _trayOnlineTestItem.Text = UiText.OnlineTestLabel;
        if (_trayQuitItem is not null) _trayQuitItem.Text = UiText.TrayQuit;
        UpdateTrayReleaseHint(_latestAvailableRelease);
        UpdateTrayState();
    }

    private void ShowMainWindow()
    {
        if (_mainWindow is null) return;
        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }
        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }
        _mainWindow.Activate();
        _mainWindow.Topmost = true;
        _mainWindow.Topmost = false;
        _mainWindow.Focus();
    }

    private bool ApplyScreenshotPreviewArgs(string[] args)
    {
        if (_mainWindow is null) return false;

        string? modelArg = GetArgValue(args, "--demo-model");
        PairingControllerModel? model = modelArg?.ToLowerInvariant() switch
        {
            "pro2" or "switch2pro" => PairingControllerModel.Switch2Pro,
            "jc2" or "joycon2" => PairingControllerModel.JoyCon2,
            "pro1" or "switchpro" => PairingControllerModel.Switch1Pro,
            _ => null
        };

        string? modeArg = GetArgValue(args, "--demo-mode");
        ConnectionModePreference? mode = modeArg?.ToLowerInvariant() switch
        {
            "usb" or "wired" => ConnectionModePreference.Usb,
            "ble" or "wireless" => ConnectionModePreference.Ble,
            "auto" => ConnectionModePreference.Auto,
            _ => null
        };

        double? frozenTime = null;
        string? timeArg = GetArgValue(args, "--demo-time");
        if (!string.IsNullOrWhiteSpace(timeArg) &&
            double.TryParse(timeArg, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedTime))
        {
            frozenTime = parsedTime;
        }

        string? viewArg = GetArgValue(args, "--view");
        bool openSettings = string.Equals(viewArg, "settings", StringComparison.OrdinalIgnoreCase);

        BridgeStatusSnapshot? connectedPreview = BuildScreenshotConnectedSnapshot(GetArgValue(args, "--demo-connected"));
        _mainWindow.ConfigureScreenshotPreview(model, mode, frozenTime, openSettings: false, connectedPreview: connectedPreview);
        return openSettings;
    }

    private static BridgeStatusSnapshot? BuildScreenshotConnectedSnapshot(string? arg)
    {
        if (string.IsNullOrWhiteSpace(arg)) return null;

        BatteryInfo sampleBat = new(8, 89, true, false, false, 3950);
        ControllerState sampleState = new() { Battery = sampleBat };

        return arg.ToLowerInvariant() switch
        {
            "pro2" => new BridgeStatusSnapshot(
                Lifecycle: BridgeLifecycleState.Connected,
                StatusDetail: "Switch 2 Pro",
                ErrorMessage: null,
                DriverInstalled: true,
                DriverVersion: "0.9.7",
                TransportName: "BLE (WinRT)",
                DeviceDescription: "Switch 2 Pro (BLE)",
                VirtualHostAttached: true,
                VirtualVhciPort: 1,
                VirtualReportMode: 0x09,
                ImuEnabled: true,
                PlayerLedMask: 0x01,
                InputRateHz: 133.0,
                TranslatedRumbles: 0,
                LatestState: sampleState,
                ActiveControllerKind: ControllerKind.Switch2Pro,
                ActiveOutputProfile: VirtualOutputProfile.Switch2Pro),
            "pro1" => new BridgeStatusSnapshot(
                Lifecycle: BridgeLifecycleState.Connected,
                StatusDetail: "Switch Pro",
                ErrorMessage: null,
                DriverInstalled: true,
                DriverVersion: "0.9.7",
                TransportName: "Bluetooth HID",
                DeviceDescription: "Switch Pro (Bluetooth)",
                VirtualHostAttached: true,
                VirtualVhciPort: 1,
                VirtualReportMode: 0x30,
                ImuEnabled: false,
                PlayerLedMask: 0x01,
                InputRateHz: 67.0,
                TranslatedRumbles: 0,
                LatestState: sampleState,
                ActiveControllerKind: ControllerKind.Switch1Pro,
                ActiveOutputProfile: VirtualOutputProfile.Xbox360),
            "jc2-lr" => new BridgeStatusSnapshot(
                Lifecycle: BridgeLifecycleState.Connected,
                StatusDetail: "Joy-Con 2 (L + R)",
                ErrorMessage: null,
                DriverInstalled: true,
                DriverVersion: "0.9.7",
                TransportName: "BLE (WinRT)",
                DeviceDescription: "Joy-Con 2 (L + R)",
                VirtualHostAttached: true,
                VirtualVhciPort: 1,
                VirtualReportMode: 0x30,
                ImuEnabled: true,
                PlayerLedMask: 0x01,
                InputRateHz: 133.0,
                JoyCon2Rates: new(133, 133),
                TranslatedRumbles: 0,
                LatestState: sampleState,
                ActiveControllerKind: ControllerKind.JoyCon2Pair,
                ActiveOutputProfile: VirtualOutputProfile.JoyCon2,
                JoyCon2LeftOutput: true,
                JoyCon2RightOutput: true,
                JoyCon2LeftConnected: true,
                JoyCon2RightConnected: true,
                JoyCon2LeftBattery: sampleBat,
                JoyCon2RightBattery: sampleBat),
            "jc2-l" => new BridgeStatusSnapshot(
                Lifecycle: BridgeLifecycleState.Connected,
                StatusDetail: "Joy-Con 2 (L)",
                ErrorMessage: null,
                DriverInstalled: true,
                DriverVersion: "0.9.7",
                TransportName: "BLE (WinRT)",
                DeviceDescription: "Joy-Con 2 (L)",
                VirtualHostAttached: true,
                VirtualVhciPort: 1,
                VirtualReportMode: 0x30,
                ImuEnabled: true,
                PlayerLedMask: 0x01,
                InputRateHz: 133.0,
                JoyCon2Rates: new(133, null),
                TranslatedRumbles: 0,
                LatestState: sampleState,
                ActiveControllerKind: ControllerKind.JoyCon2Pair,
                ActiveOutputProfile: VirtualOutputProfile.JoyCon2,
                JoyCon2LeftOutput: true,
                JoyCon2RightOutput: false,
                JoyCon2LeftConnected: true,
                JoyCon2RightConnected: false,
                JoyCon2LeftBattery: sampleBat,
                JoyCon2RightBattery: null),
            "jc2-r" => new BridgeStatusSnapshot(
                Lifecycle: BridgeLifecycleState.Connected,
                StatusDetail: "Joy-Con 2 (R)",
                ErrorMessage: null,
                DriverInstalled: true,
                DriverVersion: "0.9.7",
                TransportName: "BLE (WinRT)",
                DeviceDescription: "Joy-Con 2 (R)",
                VirtualHostAttached: true,
                VirtualVhciPort: 1,
                VirtualReportMode: 0x30,
                ImuEnabled: true,
                PlayerLedMask: 0x01,
                InputRateHz: 67.0,
                JoyCon2Rates: new(null, 67),
                TranslatedRumbles: 0,
                LatestState: sampleState,
                ActiveControllerKind: ControllerKind.JoyCon2Pair,
                ActiveOutputProfile: VirtualOutputProfile.JoyCon2,
                JoyCon2LeftOutput: false,
                JoyCon2RightOutput: true,
                JoyCon2LeftConnected: false,
                JoyCon2RightConnected: true,
                JoyCon2LeftBattery: null,
                JoyCon2RightBattery: sampleBat),
            _ => null
        };
    }

    private async Task CaptureScreenshotAndExitAsync(string outputPath, bool openSettingsAfterShow)
    {
        if (_mainWindow is null)
        {
            Shutdown(1);
            return;
        }

        // CenterScreen would override the off-screen coordinates and allow hover styles.
        _mainWindow.WindowStartupLocation = WindowStartupLocation.Manual;
        _mainWindow.ShowActivated = false;
        _mainWindow.IsHitTestVisible = false;
        _mainWindow.ShowInTaskbar = false;
        _mainWindow.Left = -2000;
        _mainWindow.Top = -2000;

        // A frozen animation clock doesn't guarantee that WPF has rendered the window.
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnContentRendered(object? sender, EventArgs e) => rendered.TrySetResult();
        _mainWindow.ContentRendered += OnContentRendered;
        try
        {
            _mainWindow.Show();
            await rendered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            _mainWindow.ContentRendered -= OnContentRendered;
        }

        if (openSettingsAfterShow)
        {
            _mainWindow.ShowSettingsView();
        }
        else if (!_mainWindow.PairingDemoCanvas.FrozenTimeSeconds.HasValue)
        {
            // Let a live preview advance when no --demo-time was requested.
            await Task.Delay(250);
        }
        await Dispatcher.InvokeAsync(_mainWindow.UpdateLayout, DispatcherPriority.ApplicationIdle);

        FrameworkElement target = _mainWindow.Content as FrameworkElement ?? _mainWindow;
        Thickness pad = target.Margin;
        double logicalW = target.ActualWidth + pad.Left + pad.Right;
        double logicalH = target.ActualHeight + pad.Top + pad.Bottom;
        double dpiScale = VisualTreeHelper.GetDpi(target).PixelsPerDip;
        int width = Math.Max(1, (int)Math.Round(logicalW * dpiScale));
        int height = Math.Max(1, (int)Math.Round(logicalH * dpiScale));
        var rtb = new RenderTargetBitmap(width, height, 96.0 * dpiScale, 96.0 * dpiScale, PixelFormats.Pbgra32);

        // Fill window background + StackPanel outer margin so the exported PNG has clean framing.
        var dv = new DrawingVisual();
        using (DrawingContext dc = dv.RenderOpen())
        {
            dc.DrawRectangle(_mainWindow.Background, null, new Rect(0, 0, logicalW, logicalH));
            dc.DrawRectangle(new VisualBrush(target), null, new Rect(pad.Left, pad.Top, target.ActualWidth, target.ActualHeight));
        }
        rtb.Render(dv);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        await using (FileStream fs = File.Create(outputPath))
        {
            encoder.Save(fs);
        }

        await RequestExitAsync();
    }

    private void HandleSessionEnding()
    {
        if (Interlocked.Exchange(ref _exiting, 1) != 0) return;

        _ipcListenerCts?.Cancel();

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        if (_mainWindow is not null)
        {
            _mainWindow.AllowClose();
        }

        BridgeControllerService? service = _service;
        if (service is not null)
        {
            try
            {
                // Run async hardware stop-rumble + usbip detach on thread pool with bounded synchronous wait
                // so Windows waits for clean teardown without deadlocking the WPF UI dispatcher.
                Task.Run(() => service.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(2));
            }
            catch { /* best-effort teardown during OS shutdown/logoff */ }
        }

        DisposeNativeResources();
    }

    private Task RequestExitAsync() => RequestExitCoreAsync(afterReleaseAction: null);

    private Task RequestExitForUpdateAsync(Action afterReleaseAction) => RequestExitCoreAsync(afterReleaseAction);

    private async Task RequestExitCoreAsync(Action? afterReleaseAction)
    {
        if (Interlocked.Exchange(ref _exiting, 1) != 0) return;

        _ipcListenerCts?.Cancel();

        await Dispatcher.InvokeAsync(() =>
        {
            if (_trayIcon is not null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }

            if (_mainWindow is not null)
            {
                _mainWindow.AllowClose();
                _mainWindow.Close();
            }
        });

        if (_service is not null)
        {
            await _service.DisposeAsync();
        }

        // Release single-instance mutex BEFORE launching the updated process so it acquires ownership cleanly.
        DisposeNativeResources();

        int exitCode = 0;
        if (afterReleaseAction is not null)
        {
            try
            {
                afterReleaseAction();
            }
            catch (Exception ex)
            {
                exitCode = 1;
                await Dispatcher.InvokeAsync(() =>
                {
                    System.Windows.MessageBox.Show(
                        ex.Message,
                        UiText.AppTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                });
            }
        }

        await Dispatcher.InvokeAsync(() => Shutdown(exitCode));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DisposeNativeResources();
        base.OnExit(e);
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Suspend || Volatile.Read(ref _exiting) != 0) return;

        BridgeControllerService? service = _service;
        if (service is null || service.Lifecycle is BridgeLifecycleState.Disconnected or BridgeLifecycleState.Error)
        {
            return;
        }

        _fileLogger?.WriteLine("[APP] System suspending; cancelling in-flight ops and disconnecting active controller...");
        try
        {
            _mainWindow?.CancelInFlightOperations();
            // Bounded wait off the UI thread so Windows sleep cleanly detaches USB/IP and releases OS mouse buttons.
            Task.Run(() => service.DisconnectAsync()).Wait(TimeSpan.FromMilliseconds(1500));
        }
        catch { /* best effort before OS suspend */ }
    }

    private void DisposeNativeResources()
    {
        if (_powerModeSubscribed)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _powerModeSubscribed = false;
        }
        if (_userPreferenceSubscribed)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _userPreferenceSubscribed = false;
        }
        if (_fileLogger is not null)
        {
            if (_service is not null)
            {
                _service.LogEmitted -= _fileLogger.WriteLine;
            }
            _fileLogger.Dispose();
            _fileLogger = null;
        }
        if (_trayIcon is not null)
        {
            try { _trayIcon.Visible = false; } catch { /* ignored */ }
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        _idleIcon?.Dispose();
        _idleIcon = null;
        _connectedIcon?.Dispose();
        _connectedIcon = null;
        _activateEvent?.Dispose();
        _activateEvent = null;
        _shutdownEvent?.Dispose();
        _shutdownEvent = null;
        _ipcListenerCts?.Dispose();
        _ipcListenerCts = null;
        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { /* ignored */ }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
    }

    private void StartIpcListener()
    {
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, AppDeploymentManager.ActivateEventName);
        _shutdownEvent = new EventWaitHandle(false, EventResetMode.AutoReset, AppDeploymentManager.ShutdownEventName);
        _ipcListenerCts = new CancellationTokenSource();
        CancellationToken ct = _ipcListenerCts.Token;

        _ = Task.Run(() =>
        {
            WaitHandle[] handles = [_activateEvent, _shutdownEvent, ct.WaitHandle];
            while (!ct.IsCancellationRequested)
            {
                int idx = WaitHandle.WaitAny(handles);
                if (idx == 0)
                {
                    Dispatcher.BeginInvoke(ShowMainWindow);
                }
                else if (idx == 1)
                {
                    _ = Dispatcher.InvokeAsync(RequestExitAsync);
                    break;
                }
                else
                {
                    break;
                }
            }
        }, CancellationToken.None);
    }

    private static string? GetArgValue(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }
}
