using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Gamepadly.Desktop.Windows.Runtime;
using Gamepadly.Desktop.Windows.Service;
using Gamepadly.Desktop.Windows.Settings;
using Forms = System.Windows.Forms;
using WpfApp = System.Windows.Application;

namespace Gamepadly.Desktop.App;

public partial class App : WpfApp
{
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private EventWaitHandle? _shutdownEvent;
    private CancellationTokenSource? _ipcListenerCts;

    private BridgeControllerService? _service;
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
        string? cliLang = GetArgValue(e.Args, "--lang");
        UiText.SetCliLanguageOverride(cliLang);

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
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

        string? screenshotPath = GetArgValue(e.Args, "--screenshot");
        bool isScreenshot = !string.IsNullOrWhiteSpace(screenshotPath);
        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        bool forcePortable = e.Args.Any(a => a.Equals("--portable", StringComparison.OrdinalIgnoreCase));
        int waitPid = int.TryParse(GetArgValue(e.Args, "--wait-pid"), out int parsedPid) ? parsedPid : 0;

        string currentExe = Environment.ProcessPath ?? string.Empty;
        string currentVersion = AppUpdateManager.GetCurrentAppVersion();

        if (!isScreenshot)
        {
            RelocationOutcome relocation = AppDeploymentManager.EnsureCanonicalLocationIfNeeded(
                currentExe,
                currentVersion,
                e.Args);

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
        string settingsPath = BridgeSettingsStore.ResolveDefaultFilePath(AppContext.BaseDirectory, forcePortable);
        BridgeSettings settings = isScreenshot ? new BridgeSettings() : BridgeSettingsStore.Load(settingsPath);
        UiText.SetLanguagePreference(settings.Language);
        _service = new BridgeControllerService();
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

        await _service.RefreshDriverStatusAsync();
        _mainWindow.RefreshFromService();
        UpdateTrayState();

        if (isScreenshot)
        {
            await CaptureScreenshotAndExitAsync(screenshotPath!);
            return;
        }

        if (!startMinimized)
        {
            ShowMainWindow();
        }

        _mainWindow.StartAutoUpdateMonitor();
    }

    private void SetupTrayIcon()
    {
        _idleIcon = AppIconFactory.CreateTrayIcon(connected: false);
        _connectedIcon = AppIconFactory.CreateTrayIcon(connected: true);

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
            Text = UiText.AppTitle,
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(ShowMainWindow);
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

    private void UpdateTrayState()
    {
        if (_trayIcon is null || _service is null) return;

        BridgeStatusSnapshot snap = _service.GetSnapshot();
        bool isConnected = snap.Lifecycle == BridgeLifecycleState.Connected;
        bool isBusy = snap.Lifecycle is BridgeLifecycleState.Connecting or BridgeLifecycleState.Disconnecting;

        _trayIcon.Icon = isConnected ? _connectedIcon : _idleIcon;
        string stateText = snap.Lifecycle switch
        {
            BridgeLifecycleState.Connected => $"{UiText.AppTitle} · {UiText.Connected} ({snap.InputRateHz:F0} Hz)",
            BridgeLifecycleState.Connecting => $"{UiText.AppTitle} · {UiText.Connecting}",
            BridgeLifecycleState.Error => $"{UiText.AppTitle} · {UiText.ErrorTitle}",
            _ => $"{UiText.AppTitle} · {UiText.Disconnected}"
        };
        _trayIcon.Text = stateText.Length > 63 ? stateText[..63] : stateText;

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

    private async Task CaptureScreenshotAndExitAsync(string outputPath)
    {
        if (_mainWindow is null)
        {
            Shutdown(1);
            return;
        }

        _mainWindow.ShowInTaskbar = false;
        _mainWindow.Left = -2000;
        _mainWindow.Top = -2000;
        _mainWindow.Show();
        await Task.Delay(250);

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

    private void DisposeNativeResources()
    {
        _idleIcon?.Dispose();
        _connectedIcon?.Dispose();
        _activateEvent?.Dispose();
        _shutdownEvent?.Dispose();
        _ipcListenerCts?.Dispose();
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
