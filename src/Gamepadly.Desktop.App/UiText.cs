using System.Globalization;

namespace Gamepadly.Desktop.App;

internal static class UiText
{
    private static bool? _isZhOverride;

    public static bool IsZh => _isZhOverride
        ?? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);

    public static void SetLanguageOverride(string? lang)
    {
        if (string.IsNullOrWhiteSpace(lang))
        {
            _isZhOverride = null;
            return;
        }

        if (lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) _isZhOverride = true;
        else if (lang.StartsWith("en", StringComparison.OrdinalIgnoreCase)) _isZhOverride = false;
    }

    public static string AppTitle => "Gamepadly Desktop";

    public static string Connected => IsZh ? "已连接" : "Connected";
    public static string Connecting => IsZh ? "连接中…" : "Connecting...";
    public static string Disconnecting => IsZh ? "断开中…" : "Disconnecting...";
    public static string Disconnected => IsZh ? "未连接" : "Disconnected";
    public static string ErrorTitle => IsZh ? "连接异常" : "Connection Error";

    public static string BtnConnect => IsZh ? "连接" : "Connect";
    public static string BtnDisconnect => IsZh ? "断开" : "Disconnect";
    public static string BtnCancel => IsZh ? "取消" : "Cancel";
    public static string BtnScan => IsZh ? "扫描" : "Scan";
    public static string BtnScanning => IsZh ? "扫描中…" : "Scanning...";

    public static string MetricBattery => IsZh ? "电量" : "Battery";
    public static string MetricRate => IsZh ? "回报率" : "Rate";
    public static string MetricVirtual => IsZh ? "虚拟设备" : "Virtual";
    public static string MetricGyro => IsZh ? "陀螺仪" : "Gyro";
    public static string GyroOn => IsZh ? "已启用" : "Active";
    public static string GyroIdle => IsZh ? "待命" : "Standby";
    public static string ChargingSuffix => IsZh ? " 充电" : " CHG";

    public static string SectionConnection => IsZh ? "连接" : "Connection";
    public static string ModeAuto => IsZh ? "自动" : "Auto";
    public static string ModeBle => IsZh ? "无线 BLE" : "Wireless BLE";
    public static string ModeUsb => IsZh ? "有线 USB" : "Wired USB";
    public static string WirelessDeviceLabel => IsZh ? "无线手柄" : "Wireless Device";
    public static string NoDeviceRemembered => IsZh ? "自动搜索附近手柄" : "Auto-discover nearby";

    public static string SectionTuning => IsZh ? "调校" : "Tuning";
    public static string StickDeadzoneLabel => IsZh ? "摇杆死区" : "Stick Deadzone";
    public static string RumbleGainLabel => IsZh ? "震动强度" : "Rumble Strength";
    public static string BtnResetCenter => IsZh ? "重置摇杆居中" : "Reset Stick Center";
    public static string BtnResetGyro => IsZh ? "重置陀螺仪零偏" : "Zero Gyro Bias";

    public static string SectionSystem => IsZh ? "系统" : "System";
    public static string DriverLabel => IsZh ? "虚拟驱动" : "Virtual Driver";
    public static string DriverReady => IsZh ? "已就绪" : "Ready";
    public static string DriverMissing => IsZh ? "未安装" : "Not Installed";
    public static string BtnInstallDriver => IsZh ? "一键安装驱动" : "Install Driver";
    public static string DriverDownloading(int? pct) => pct.HasValue
        ? (IsZh ? $"下载中 {pct.Value}%" : $"Downloading {pct.Value}%")
        : (IsZh ? "下载中…" : "Downloading...");
    public static string DriverVerifying => IsZh ? "校验中…" : "Verifying...";
    public static string DriverInstalling => IsZh ? "安装中…" : "Installing...";
    public static string DriverRebootNotice => IsZh
        ? "虚拟驱动已安装完成，请重启电脑一次使其生效（此后使用与软件升级均免重启）。"
        : "Virtual driver installed. Please restart Windows once to activate it (future app updates do not require a reboot).";
    public static string BtnRefresh => IsZh ? "刷新" : "Refresh";
    public static string StartWithWindowsLabel => IsZh ? "开机静默启动到托盘" : "Launch minimized on sign-in";
    public static string AutoConnectLabel => IsZh ? "启动后自动连接" : "Auto-connect on launch";

    public static string TrayOpen => IsZh ? "打开主窗口" : "Open Gamepadly Desktop";
    public static string TrayCheckUpdate => IsZh ? "检查更新" : "Check for Updates";
    public static string TrayUpdateAvailable(string version) => IsZh ? $"更新至 v{version}…" : $"Update to v{version}...";
    public static string TrayQuit => IsZh ? "退出" : "Quit";
    public static string ReadyHint => IsZh ? "等待连接 Switch 2 Pro 手柄" : "Ready for Switch 2 Pro Controller";
    public static string VirtualPortPrefix => IsZh ? "Pro 1 · 端口 " : "Pro 1 · Port ";
    public static string ScanNotFound => IsZh
        ? "未发现 Switch 2 Pro 广播，请按住手柄顶部配对键后重试。"
        : "No Switch 2 Pro found. Hold the top sync button and retry.";

    public static string UpdateLabel => IsZh ? "软件更新" : "Updates";
    public static string BtnCheckUpdate => IsZh ? "检查更新" : "Check";
    public static string BtnCheckingUpdate => IsZh ? "检查中…" : "Checking...";
    public static string BtnUpdateNow => IsZh ? "立即更新" : "Update";
    public static string UpdateUpToDate => IsZh ? "已是最新" : "Up to date";
    public static string UpdateAvailableTag(string version) => IsZh ? $"v{version} 可用" : $"v{version} available";
    public static string UpdateDownloading(int? pct) => pct.HasValue
        ? (IsZh ? $"下载中 {pct.Value}%" : $"Downloading {pct.Value}%")
        : (IsZh ? "下载中…" : "Downloading...");
    public static string UpdateVerifying => IsZh ? "校验中…" : "Verifying...";
    public static string UpdateRestarting => IsZh ? "重启中…" : "Restarting...";
    public static string UpdateConfirmBody(string version, bool useSetup) => useSetup
        ? (IsZh
            ? $"发现新版本 v{version}。\n\n将从 GitHub Releases 下载并校验 SHA-256 后启动新版安装程序（当前手柄连接会先安全断开）。是否继续？"
            : $"Version v{version} is available.\n\nDownload from GitHub Releases, verify SHA-256, disconnect any active controller, and launch the new installer?")
        : (IsZh
            ? $"发现新版本 v{version}。\n\n将从 GitHub Releases 下载并校验 SHA-256 后自动替换并重启（当前手柄连接会先安全断开）。是否继续？"
            : $"Version v{version} is available.\n\nDownload from GitHub Releases, verify SHA-256, disconnect any active controller, and restart automatically?");

    public static string AlreadyRunningElevatedNotice => IsZh
        ? "Gamepadly Desktop 已在管理员模式下运行，请从系统托盘打开或先退出后再启动。"
        : "Gamepadly Desktop is already running in elevated mode. Open or quit it from the system tray first.";
    public static string UpgradeQuitOldNotice => IsZh
        ? "检测到旧版 Gamepadly Desktop 正在运行且未能自动退出。\n\n请先右键系统托盘退出旧版，再重新运行本程序。"
        : "An older instance of Gamepadly Desktop is still running.\n\nPlease quit it from the system tray first, then run this version again.";
}
