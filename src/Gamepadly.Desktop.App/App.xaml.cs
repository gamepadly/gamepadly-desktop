using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Gamepadly.Desktop.Windows.Service;
using Gamepadly.Desktop.Windows.Settings;
using Forms = System.Windows.Forms;
using WpfApp = System.Windows.Application;

namespace Gamepadly.Desktop.App;

public partial class App : WpfApp
{
    private const string SingleInstanceMutexName = @"Local\Gamepadly.Desktop.SingleInstance";
    private const string ActivateEventName = @"Local\Gamepadly.Desktop.ActivateWindow";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _activateEvent;
    private CancellationTokenSource? _activateListenerCts;

    private BridgeControllerService? _service;
    private MainWindow? _mainWindow;
    private Forms.NotifyIcon? _trayIcon;
    private Forms.ToolStripMenuItem? _trayConnectItem;
    private System.Drawing.Icon? _idleIcon;
    private System.Drawing.Icon? _connectedIcon;
    private int _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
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
        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

        if (string.IsNullOrWhiteSpace(screenshotPath))
        {
            _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
            if (!createdNew)
            {
                SignalExistingInstance();
                Shutdown(0);
                return;
            }
            StartActivateListener();
        }

        BridgeSettings settings = BridgeSettingsStore.Load();
        _service = new BridgeControllerService();
        _mainWindow = new MainWindow(_service, settings, RequestExitAsync);

        if (string.IsNullOrWhiteSpace(screenshotPath))
        {
            SetupTrayIcon();
            _service.StateChanged += () => Dispatcher.BeginInvoke(UpdateTrayState);
        }

        SessionEnding += (_, _) => HandleSessionEnding();

        await _service.RefreshDriverStatusAsync();
        _mainWindow.RefreshFromService();
        UpdateTrayState();

        if (!string.IsNullOrWhiteSpace(screenshotPath))
        {
            await CaptureScreenshotAndExitAsync(screenshotPath);
            return;
        }

        if (!startMinimized)
        {
            ShowMainWindow();
        }

        if (settings.AutoConnectOnLaunch)
        {
            _ = _mainWindow.TriggerConnectAsync();
        }
    }

    private void SetupTrayIcon()
    {
        _idleIcon = AppIconFactory.CreateTrayIcon(connected: false);
        _connectedIcon = AppIconFactory.CreateTrayIcon(connected: true);

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(UiText.TrayOpen, null, (_, _) => ShowMainWindow());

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
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(UiText.TrayQuit, null, (_, _) => _ = Dispatcher.InvokeAsync(RequestExitAsync));

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _idleIcon,
            Text = UiText.AppTitle,
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(ShowMainWindow);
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

        double dpiScale = VisualTreeHelper.GetDpi(_mainWindow).PixelsPerDip;
        int width = Math.Max(1, (int)Math.Round(_mainWindow.ActualWidth * dpiScale));
        int height = Math.Max(1, (int)Math.Round(_mainWindow.ActualHeight * dpiScale));
        var rtb = new RenderTargetBitmap(width, height, 96.0 * dpiScale, 96.0 * dpiScale, PixelFormats.Pbgra32);
        rtb.Render(_mainWindow);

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

        _activateListenerCts?.Cancel();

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

    private async Task RequestExitAsync()
    {
        if (Interlocked.Exchange(ref _exiting, 1) != 0) return;

        _activateListenerCts?.Cancel();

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

        DisposeNativeResources();

        await Dispatcher.InvokeAsync(() => Shutdown(0));
    }

    private void DisposeNativeResources()
    {
        _idleIcon?.Dispose();
        _connectedIcon?.Dispose();
        _activateEvent?.Dispose();
        _activateListenerCts?.Dispose();
        _singleInstanceMutex?.Dispose();
    }

    private void StartActivateListener()
    {
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _activateListenerCts = new CancellationTokenSource();
        CancellationToken ct = _activateListenerCts.Token;

        _ = Task.Run(() =>
        {
            WaitHandle[] handles = [_activateEvent, ct.WaitHandle];
            while (!ct.IsCancellationRequested)
            {
                int idx = WaitHandle.WaitAny(handles);
                if (idx == 0)
                {
                    Dispatcher.BeginInvoke(ShowMainWindow);
                }
                else
                {
                    break;
                }
            }
        }, CancellationToken.None);
    }

    private static void SignalExistingInstance()
    {
        try
        {
            using EventWaitHandle ev = EventWaitHandle.OpenExisting(ActivateEventName);
            ev.Set();
        }
        catch { /* ignored */ }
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
