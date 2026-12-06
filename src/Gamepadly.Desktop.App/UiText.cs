using System.Globalization;

namespace Gamepadly.Desktop.App;

internal static class UiText
{
    public static bool IsZh { get; } =
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);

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
    public static string NoDeviceRemembered => IsZh ? "自动搜索附近手柄" : "Auto-discover nearby controller";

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
    public static string TrayQuit => IsZh ? "退出" : "Quit";
    public static string ReadyHint => IsZh ? "等待连接 Switch 2 Pro 手柄" : "Ready for Switch 2 Pro Controller";
    public static string VirtualPortPrefix => IsZh ? "Pro 1 · 端口 " : "Pro 1 · Port ";
    public static string ScanNotFound => IsZh
        ? "未发现 Switch 2 Pro 广播，请按住手柄顶部配对键后重试。"
        : "No Switch 2 Pro found. Hold the top sync button and retry.";
}
