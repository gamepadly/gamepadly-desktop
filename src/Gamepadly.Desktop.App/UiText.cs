using System.Globalization;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Windows.Transport;

namespace Gamepadly.Desktop.App;

internal enum AppLanguage
{
    En,
    ZhCn,
    ZhTw,
    Ja,
    Ko,
    Es,
    Pt,
    De,
    Fr,
    Ru
}

internal sealed record LanguageChoice(string Code, string Label)
{
    public override string ToString() => Label;
}

internal sealed record BackButtonChoice(BackButtonTarget Target, string Label)
{
    public override string ToString() => Label;
}

internal static class UiText
{
    private sealed record UiStrings
    {
        public required string Connected { get; init; }
        public required string Connecting { get; init; }
        public required string Disconnecting { get; init; }
        public required string Disconnected { get; init; }
        public required string ErrorTitle { get; init; }

        public required string BtnConnect { get; init; }
        public required string BtnDisconnect { get; init; }
        public required string BtnCancel { get; init; }
        public required string BtnScan { get; init; }
        public required string BtnScanning { get; init; }

        public required string MetricBattery { get; init; }
        public required string MetricRate { get; init; }
        public required string MetricVirtual { get; init; }
        public required string MetricGyro { get; init; }
        public required string GyroOn { get; init; }
        public required string GyroIdle { get; init; }
        public required string ChargingSuffix { get; init; }

        public required string SectionConnection { get; init; }
        public required string ModeAuto { get; init; }
        public required string ModeBle { get; init; }
        public required string ModeUsb { get; init; }
        public required string WirelessDeviceLabel { get; init; }
        public required string WiredDeviceLabel { get; init; }
        public required string NoDeviceRemembered { get; init; }
        public required string NoUsbDeviceDetected { get; init; }

        public required string SectionBackButtons { get; init; }
        public required string BackButtonsUnmapped { get; init; }
        public required string GripLeftLabel { get; init; }
        public required string GripRightLabel { get; init; }
        public required string BtnClearBackButtons { get; init; }
        public required string TargetNone { get; init; }
        public required string TargetL3 { get; init; }
        public required string TargetR3 { get; init; }
        public required string TargetDPadUp { get; init; }
        public required string TargetDPadDown { get; init; }
        public required string TargetDPadLeft { get; init; }
        public required string TargetDPadRight { get; init; }
        public required string TargetPlus { get; init; }
        public required string TargetMinus { get; init; }
        public required string TargetHome { get; init; }
        public required string TargetCapture { get; init; }

        public required string SectionTuning { get; init; }
        public required string TuningSummaryFmt { get; init; }
        public required string StickDeadzoneLabel { get; init; }
        public required string RumbleGainLabel { get; init; }
        public required string BtnResetCenter { get; init; }
        public required string BtnResetGyro { get; init; }

        public required string SectionSystem { get; init; }
        public required string DriverLabel { get; init; }
        public required string DriverReady { get; init; }
        public required string DriverMissing { get; init; }
        public required string BtnInstallDriver { get; init; }
        public required string DriverDownloadingFmt { get; init; }
        public required string DriverDownloadingPlain { get; init; }
        public required string DriverVerifying { get; init; }
        public required string DriverInstalling { get; init; }
        public required string DriverRebootNotice { get; init; }
        public required string BtnRefresh { get; init; }
        public required string LanguageLabel { get; init; }
        public required string LanguageFollowSystem { get; init; }
        public required string StartWithWindowsLabel { get; init; }
        public required string AutoCheckUpdatesLabel { get; init; }

        public required string TrayOpen { get; init; }
        public required string OnlineTestLabel { get; init; }
        public required string TrayCheckUpdate { get; init; }
        public required string TrayUpdateAvailableFmt { get; init; }
        public required string TrayQuit { get; init; }
        public required string QuitAppLabel { get; init; }
        public required string ReadyHint { get; init; }
        public required string ScanNotFound { get; init; }
        public required string BleNoAdapter { get; init; }
        public required string BleUnsupported { get; init; }
        public required string BleRadioOff { get; init; }
        public required string BleBlockedByPolicy { get; init; }

        public required string UpdateLabel { get; init; }
        public required string BtnCheckUpdate { get; init; }
        public required string BtnCheckingUpdate { get; init; }
        public required string BtnUpdateNow { get; init; }
        public required string UpdateUpToDate { get; init; }
        public required string UpdateAvailableTagFmt { get; init; }
        public required string UpdateDownloadingFmt { get; init; }
        public required string UpdateDownloadingPlain { get; init; }
        public required string UpdateVerifying { get; init; }
        public required string UpdateRestarting { get; init; }
        public required string UpdateConfirmSetupFmt { get; init; }
        public required string UpdateConfirmSwapFmt { get; init; }
        public required string UpdateNotifyTitleFmt { get; init; }
        public required string UpdateNotifyBody { get; init; }

        public required string AlreadyRunningElevatedNotice { get; init; }
        public required string UpgradeQuitOldNotice { get; init; }
    }

    private static AppLanguage? _cliOverride;
    private static AppLanguage? _userPreference;

    public static AppLanguage ActiveLanguage =>
        _cliOverride ?? _userPreference ?? ResolveSystemLanguage(CultureInfo.CurrentUICulture);

    private static UiStrings S => Bundles[ActiveLanguage];

    public static string PreferredFontFamily => ActiveLanguage switch
    {
        AppLanguage.ZhCn => "Microsoft YaHei UI, Segoe UI",
        AppLanguage.ZhTw => "Microsoft JhengHei UI, Segoe UI",
        AppLanguage.Ja => "Yu Gothic UI, Meiryo UI, Segoe UI",
        AppLanguage.Ko => "Malgun Gothic, Segoe UI",
        _ => "Segoe UI, Microsoft YaHei UI"
    };

    public static void SetCliLanguageOverride(string? lang)
    {
        if (string.IsNullOrWhiteSpace(lang))
        {
            _cliOverride = null;
            return;
        }

        string norm = BridgeSettings.NormalizeLanguageCode(lang);
        _cliOverride = norm == "auto" ? null : ParseLanguage(norm);
    }

    public static void SetLanguagePreference(string? preference)
    {
        string norm = BridgeSettings.NormalizeLanguageCode(preference);
        _userPreference = norm == "auto" ? null : ParseLanguage(norm);
    }

    public static IReadOnlyList<LanguageChoice> GetLanguageChoices() =>
    [
        new("auto", LanguageFollowSystem),
        new("en", "English"),
        new("zh-CN", "简体中文"),
        new("zh-TW", "繁體中文"),
        new("ja", "日本語"),
        new("ko", "한국어"),
        new("es", "Español"),
        new("pt", "Português"),
        new("de", "Deutsch"),
        new("fr", "Français"),
        new("ru", "Русский")
    ];

    private static AppLanguage ResolveSystemLanguage(CultureInfo culture)
    {
        string name = culture.Name;
        if (name.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("zh-TW", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("zh-HK", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("zh-MO", StringComparison.OrdinalIgnoreCase))
        {
            return AppLanguage.ZhTw;
        }

        return culture.TwoLetterISOLanguageName.ToLowerInvariant() switch
        {
            "zh" => AppLanguage.ZhCn,
            "ja" => AppLanguage.Ja,
            "ko" => AppLanguage.Ko,
            "es" => AppLanguage.Es,
            "pt" => AppLanguage.Pt,
            "de" => AppLanguage.De,
            "fr" => AppLanguage.Fr,
            "ru" => AppLanguage.Ru,
            _ => AppLanguage.En
        };
    }

    private static AppLanguage ParseLanguage(string normalizedCode) => normalizedCode switch
    {
        "zh-CN" => AppLanguage.ZhCn,
        "zh-TW" => AppLanguage.ZhTw,
        "ja" => AppLanguage.Ja,
        "ko" => AppLanguage.Ko,
        "es" => AppLanguage.Es,
        "pt" => AppLanguage.Pt,
        "de" => AppLanguage.De,
        "fr" => AppLanguage.Fr,
        "ru" => AppLanguage.Ru,
        _ => AppLanguage.En
    };

    public static string AppTitle => "Gamepadly Desktop";

    public static string Connected => S.Connected;
    public static string Connecting => S.Connecting;
    public static string Disconnecting => S.Disconnecting;
    public static string Disconnected => S.Disconnected;
    public static string ErrorTitle => S.ErrorTitle;

    public static string BtnConnect => S.BtnConnect;
    public static string BtnDisconnect => S.BtnDisconnect;
    public static string BtnCancel => S.BtnCancel;
    public static string BtnScan => S.BtnScan;
    public static string BtnScanning => S.BtnScanning;

    public static string MetricBattery => S.MetricBattery;
    public static string MetricRate => S.MetricRate;
    public static string MetricVirtual => S.MetricVirtual;
    public static string MetricGyro => S.MetricGyro;
    public static string GyroOn => S.GyroOn;
    public static string GyroIdle => S.GyroIdle;
    public static string ChargingSuffix => S.ChargingSuffix;

    public static string SectionConnection => S.SectionConnection;
    public static string ModeAuto => S.ModeAuto;
    public static string ModeBle => S.ModeBle;
    public static string ModeUsb => S.ModeUsb;
    public static string WirelessDeviceLabel => S.WirelessDeviceLabel;
    public static string WiredDeviceLabel => S.WiredDeviceLabel;
    public static string NoDeviceRemembered => S.NoDeviceRemembered;
    public static string NoUsbDeviceDetected => S.NoUsbDeviceDetected;

    public static IReadOnlyList<BackButtonChoice> GetBackButtonChoices()
    {
        var list = new List<BackButtonChoice>(BackButtonMapping.AllTargets.Count);
        foreach (BackButtonTarget target in BackButtonMapping.AllTargets)
        {
            list.Add(new BackButtonChoice(target, FormatBackButtonTarget(target)));
        }
        return list;
    }

    public static string FormatBackButtonTarget(BackButtonTarget target) => target switch
    {
        BackButtonTarget.None => S.TargetNone,
        BackButtonTarget.A => "A",
        BackButtonTarget.B => "B",
        BackButtonTarget.X => "X",
        BackButtonTarget.Y => "Y",
        BackButtonTarget.L => "L",
        BackButtonTarget.R => "R",
        BackButtonTarget.ZL => "ZL",
        BackButtonTarget.ZR => "ZR",
        BackButtonTarget.L3 => S.TargetL3,
        BackButtonTarget.R3 => S.TargetR3,
        BackButtonTarget.DPadUp => S.TargetDPadUp,
        BackButtonTarget.DPadDown => S.TargetDPadDown,
        BackButtonTarget.DPadLeft => S.TargetDPadLeft,
        BackButtonTarget.DPadRight => S.TargetDPadRight,
        BackButtonTarget.Plus => S.TargetPlus,
        BackButtonTarget.Minus => S.TargetMinus,
        BackButtonTarget.Home => S.TargetHome,
        BackButtonTarget.Capture => S.TargetCapture,
        _ => S.TargetNone
    };

    public static string BackButtonsSummary(BackButtonMapping mapping)
    {
        BackButtonMapping clean = mapping.Sanitize();
        if (!clean.IsActive)
        {
            return S.BackButtonsUnmapped;
        }

        if (clean.GripLeft != BackButtonTarget.None && clean.GripRight != BackButtonTarget.None)
        {
            return $"GL→{BackButtonMapping.ToShortSymbol(clean.GripLeft)} · GR→{BackButtonMapping.ToShortSymbol(clean.GripRight)}";
        }

        return clean.GripLeft != BackButtonTarget.None
            ? $"GL→{BackButtonMapping.ToShortSymbol(clean.GripLeft)}"
            : $"GR→{BackButtonMapping.ToShortSymbol(clean.GripRight)}";
    }

    public static string SectionBackButtons => S.SectionBackButtons;
    public static string BackButtonsUnmapped => S.BackButtonsUnmapped;
    public static string GripLeftLabel => S.GripLeftLabel;
    public static string GripRightLabel => S.GripRightLabel;
    public static string BtnClearBackButtons => S.BtnClearBackButtons;

    public static string SectionTuning => S.SectionTuning;
    public static string TuningSummary(double deadzonePct, double rumblePct) =>
        string.Format(CultureInfo.InvariantCulture, S.TuningSummaryFmt, deadzonePct, rumblePct);
    public static string StickDeadzoneLabel => S.StickDeadzoneLabel;
    public static string RumbleGainLabel => S.RumbleGainLabel;
    public static string BtnResetCenter => S.BtnResetCenter;
    public static string BtnResetGyro => S.BtnResetGyro;

    public static string SectionSystem => S.SectionSystem;
    public static string DriverLabel => S.DriverLabel;
    public static string DriverReady => S.DriverReady;
    public static string DriverMissing => S.DriverMissing;
    public static string BtnInstallDriver => S.BtnInstallDriver;
    public static string DriverDownloading(int? pct) => pct.HasValue
        ? string.Format(CultureInfo.InvariantCulture, S.DriverDownloadingFmt, pct.Value)
        : S.DriverDownloadingPlain;
    public static string DriverVerifying => S.DriverVerifying;
    public static string DriverInstalling => S.DriverInstalling;
    public static string DriverRebootNotice => S.DriverRebootNotice;
    public static string BtnRefresh => S.BtnRefresh;
    public static string LanguageLabel => S.LanguageLabel;
    public static string LanguageFollowSystem => S.LanguageFollowSystem;
    public static string StartWithWindowsLabel => S.StartWithWindowsLabel;
    public static string AutoCheckUpdatesLabel => S.AutoCheckUpdatesLabel;

    public static string TrayOpen => S.TrayOpen;
    public static string OnlineTestLabel => S.OnlineTestLabel;
    public static string OnlineTestUrl => ActiveLanguage is AppLanguage.ZhCn or AppLanguage.ZhTw
        ? "https://gamepadly.com/zh/"
        : "https://gamepadly.com/";
    public static string TrayCheckUpdate => S.TrayCheckUpdate;
    public static string TrayUpdateAvailable(string version) =>
        string.Format(CultureInfo.InvariantCulture, S.TrayUpdateAvailableFmt, version);
    public static string TrayQuit => S.TrayQuit;
    public static string QuitAppLabel => S.QuitAppLabel;
    public static string ReadyHint => S.ReadyHint;
    public static string ScanNotFound => S.ScanNotFound;

    public static string FormatBleScanError(BleScanFailureReason reason, string? fallback) => reason switch
    {
        BleScanFailureReason.NoBluetoothAdapter => S.BleNoAdapter,
        BleScanFailureReason.BluetoothLowEnergyUnsupported => S.BleUnsupported,
        BleScanFailureReason.BluetoothRadioOff => S.BleRadioOff,
        BleScanFailureReason.BluetoothDisabledByPolicy => S.BleBlockedByPolicy,
        _ => string.IsNullOrWhiteSpace(fallback) ? S.ScanNotFound : fallback
    };

    public static string UpdateLabel => S.UpdateLabel;
    public static string BtnCheckUpdate => S.BtnCheckUpdate;
    public static string BtnCheckingUpdate => S.BtnCheckingUpdate;
    public static string BtnUpdateNow => S.BtnUpdateNow;
    public static string UpdateUpToDate => S.UpdateUpToDate;
    public static string UpdateAvailableTag(string version) =>
        string.Format(CultureInfo.InvariantCulture, S.UpdateAvailableTagFmt, version);
    public static string UpdateDownloading(int? pct) => pct.HasValue
        ? string.Format(CultureInfo.InvariantCulture, S.UpdateDownloadingFmt, pct.Value)
        : S.UpdateDownloadingPlain;
    public static string UpdateVerifying => S.UpdateVerifying;
    public static string UpdateRestarting => S.UpdateRestarting;
    public static string UpdateConfirmBody(string version, bool useSetup) =>
        string.Format(CultureInfo.InvariantCulture, useSetup ? S.UpdateConfirmSetupFmt : S.UpdateConfirmSwapFmt, version);
    public static string UpdateNotifyTitle(string version) =>
        string.Format(CultureInfo.InvariantCulture, S.UpdateNotifyTitleFmt, version);
    public static string UpdateNotifyBody => S.UpdateNotifyBody;

    public static string AlreadyRunningElevatedNotice => S.AlreadyRunningElevatedNotice;
    public static string UpgradeQuitOldNotice => S.UpgradeQuitOldNotice;

    private static readonly Dictionary<AppLanguage, UiStrings> Bundles = new()
    {
        [AppLanguage.En] = new UiStrings
        {
            Connected = "Connected",
            Connecting = "Connecting...",
            Disconnecting = "Disconnecting...",
            Disconnected = "Disconnected",
            ErrorTitle = "Connection Error",
            BtnConnect = "Connect",
            BtnDisconnect = "Disconnect",
            BtnCancel = "Cancel",
            BtnScan = "Scan",
            BtnScanning = "Scanning...",
            MetricBattery = "Battery",
            MetricRate = "Rate",
            MetricVirtual = "Virtual",
            MetricGyro = "Gyro",
            GyroOn = "Active",
            GyroIdle = "Standby",
            ChargingSuffix = " CHG",
            SectionConnection = "Connection",
            ModeAuto = "Auto",
            ModeBle = "Wireless BLE",
            ModeUsb = "Wired USB",
            WirelessDeviceLabel = "Wireless",
            WiredDeviceLabel = "Wired",
            NoDeviceRemembered = "Auto-discover nearby",
            NoUsbDeviceDetected = "No USB-C controller detected",
            SectionBackButtons = "Back Buttons",
            BackButtonsUnmapped = "Off",
            GripLeftLabel = "Left Back",
            GripRightLabel = "Right Back",
            BtnClearBackButtons = "Clear Mapping",
            TargetNone = "Unmapped",
            TargetL3 = "L3 (Left Stick)",
            TargetR3 = "R3 (Right Stick)",
            TargetDPadUp = "D-Pad Up",
            TargetDPadDown = "D-Pad Down",
            TargetDPadLeft = "D-Pad Left",
            TargetDPadRight = "D-Pad Right",
            TargetPlus = "+ (Plus)",
            TargetMinus = "- (Minus)",
            TargetHome = "Home",
            TargetCapture = "Capture",
            SectionTuning = "Tuning",
            TuningSummaryFmt = "Deadzone {0:F0}% · Rumble {1:F0}%",
            StickDeadzoneLabel = "Stick Deadzone",
            RumbleGainLabel = "Rumble Strength",
            BtnResetCenter = "Reset Stick Center",
            BtnResetGyro = "Zero Gyro Bias",
            SectionSystem = "System",
            DriverLabel = "Virtual Driver",
            DriverReady = "Ready",
            DriverMissing = "Not Installed",
            BtnInstallDriver = "Install Driver",
            DriverDownloadingFmt = "Downloading {0}%",
            DriverDownloadingPlain = "Downloading...",
            DriverVerifying = "Verifying...",
            DriverInstalling = "Installing...",
            DriverRebootNotice = "Virtual driver installed. Please restart Windows once to activate it (future app updates do not require a reboot).",
            BtnRefresh = "Refresh",
            LanguageLabel = "Language",
            LanguageFollowSystem = "Follow System",
            StartWithWindowsLabel = "Launch minimized on sign-in",
            AutoCheckUpdatesLabel = "Auto-check updates",
            TrayOpen = "Open Gamepadly Desktop",
            OnlineTestLabel = "Online Controller Test",
            TrayCheckUpdate = "Check for Updates",
            TrayUpdateAvailableFmt = "Update to v{0}...",
            TrayQuit = "Quit",
            QuitAppLabel = "Quit Gamepadly Desktop",
            ReadyHint = "Ready for Switch 2 Pro Controller",
            ScanNotFound = "No Switch 2 Pro found. Hold the top sync button (remove from Windows Bluetooth if previously paired) and retry.",
            BleNoAdapter = "No Bluetooth adapter detected. Turn on Bluetooth, connect a BLE adapter, or use USB-C.",
            BleUnsupported = "This Bluetooth adapter does not support Bluetooth LE (BLE). Use a BLE adapter or connect via USB-C.",
            BleRadioOff = "Windows Bluetooth is turned off. Enable Bluetooth in Windows Settings and retry.",
            BleBlockedByPolicy = "Bluetooth scanning is blocked by Windows privacy or system policy.",
            UpdateLabel = "Version",
            BtnCheckUpdate = "Check Updates",
            BtnCheckingUpdate = "Checking...",
            BtnUpdateNow = "Update",
            UpdateUpToDate = "Up to date",
            UpdateAvailableTagFmt = "v{0} available",
            UpdateDownloadingFmt = "Downloading {0}%",
            UpdateDownloadingPlain = "Downloading...",
            UpdateVerifying = "Verifying...",
            UpdateRestarting = "Restarting...",
            UpdateConfirmSetupFmt = "Version v{0} is available.\n\nDownload from GitHub Releases, verify SHA-256, disconnect any active controller, and launch the new installer?",
            UpdateConfirmSwapFmt = "Version v{0} is available.\n\nDownload from GitHub Releases, verify SHA-256, disconnect any active controller, and restart automatically?",
            UpdateNotifyTitleFmt = "Gamepadly Desktop v{0} available",
            UpdateNotifyBody = "Click to review and install the update.",
            AlreadyRunningElevatedNotice = "Gamepadly Desktop is already running in elevated mode. Open or quit it from the system tray first.",
            UpgradeQuitOldNotice = "An older instance of Gamepadly Desktop is still running.\n\nPlease quit it from the system tray first, then run this version again."
        },

        [AppLanguage.ZhCn] = new UiStrings
        {
            Connected = "已连接",
            Connecting = "连接中…",
            Disconnecting = "断开中…",
            Disconnected = "未连接",
            ErrorTitle = "连接异常",
            BtnConnect = "连接",
            BtnDisconnect = "断开",
            BtnCancel = "取消",
            BtnScan = "扫描",
            BtnScanning = "扫描中…",
            MetricBattery = "电量",
            MetricRate = "回报率",
            MetricVirtual = "虚拟设备",
            MetricGyro = "陀螺仪",
            GyroOn = "已启用",
            GyroIdle = "待命",
            ChargingSuffix = " 充电",
            SectionConnection = "连接",
            ModeAuto = "自动",
            ModeBle = "无线 BLE",
            ModeUsb = "有线 USB",
            WirelessDeviceLabel = "无线手柄",
            WiredDeviceLabel = "有线手柄",
            NoDeviceRemembered = "自动搜索附近手柄",
            NoUsbDeviceDetected = "未检测到 USB-C 手柄",
            SectionBackButtons = "背键映射",
            BackButtonsUnmapped = "未设置",
            GripLeftLabel = "左背键",
            GripRightLabel = "右背键",
            BtnClearBackButtons = "清空映射",
            TargetNone = "未映射",
            TargetL3 = "L3（左摇杆按下）",
            TargetR3 = "R3（右摇杆按下）",
            TargetDPadUp = "十字键 ↑",
            TargetDPadDown = "十字键 ↓",
            TargetDPadLeft = "十字键 ←",
            TargetDPadRight = "十字键 →",
            TargetPlus = "+（加号）",
            TargetMinus = "-（减号）",
            TargetHome = "Home",
            TargetCapture = "截图键",
            SectionTuning = "调校",
            TuningSummaryFmt = "死区 {0:F0}% · 震动 {1:F0}%",
            StickDeadzoneLabel = "摇杆死区",
            RumbleGainLabel = "震动强度",
            BtnResetCenter = "重置摇杆居中",
            BtnResetGyro = "重置陀螺仪零偏",
            SectionSystem = "系统",
            DriverLabel = "虚拟驱动",
            DriverReady = "已就绪",
            DriverMissing = "未安装",
            BtnInstallDriver = "一键安装驱动",
            DriverDownloadingFmt = "下载中 {0}%",
            DriverDownloadingPlain = "下载中…",
            DriverVerifying = "校验中…",
            DriverInstalling = "安装中…",
            DriverRebootNotice = "虚拟驱动已安装完成，请重启电脑一次使其生效（此后使用与软件升级均免重启）。",
            BtnRefresh = "刷新",
            LanguageLabel = "界面语言",
            LanguageFollowSystem = "跟随系统",
            StartWithWindowsLabel = "开机静默启动到托盘",
            AutoCheckUpdatesLabel = "自动检查更新",
            TrayOpen = "打开主窗口",
            OnlineTestLabel = "在线手柄测试",
            TrayCheckUpdate = "检查更新",
            TrayUpdateAvailableFmt = "更新至 v{0}…",
            TrayQuit = "退出",
            QuitAppLabel = "退出 Gamepadly Desktop",
            ReadyHint = "等待连接 Switch 2 Pro 手柄",
            ScanNotFound = "未发现 Switch 2 Pro 广播，请长按手柄顶部配对键至指示灯闪烁后重试（若已在系统蓝牙配对请先删除）。",
            BleNoAdapter = "未检测到蓝牙适配器，请开启蓝牙、插入支持 BLE 的蓝牙接收器，或改用 USB-C 有线连接。",
            BleUnsupported = "当前蓝牙适配器不支持低功耗蓝牙（BLE）扫描，请更换蓝牙适配器或改用 USB-C 有线连接。",
            BleRadioOff = "Windows 蓝牙已关闭，请在系统设置中开启蓝牙后重试。",
            BleBlockedByPolicy = "蓝牙扫描已被 Windows 隐私设置或系统策略拦截。",
            UpdateLabel = "当前版本",
            BtnCheckUpdate = "检查更新",
            BtnCheckingUpdate = "检查中…",
            BtnUpdateNow = "立即更新",
            UpdateUpToDate = "已是最新",
            UpdateAvailableTagFmt = "v{0} 可用",
            UpdateDownloadingFmt = "下载中 {0}%",
            UpdateDownloadingPlain = "下载中…",
            UpdateVerifying = "校验中…",
            UpdateRestarting = "重启中…",
            UpdateConfirmSetupFmt = "发现新版本 v{0}。\n\n将从 GitHub Releases 下载并校验 SHA-256 后启动新版安装程序（当前手柄连接会先安全断开）。是否继续？",
            UpdateConfirmSwapFmt = "发现新版本 v{0}。\n\n将从 GitHub Releases 下载并校验 SHA-256 后自动替换并重启（当前手柄连接会先安全断开）。是否继续？",
            UpdateNotifyTitleFmt = "发现新版本 v{0}",
            UpdateNotifyBody = "点击查看并更新 Gamepadly Desktop。",
            AlreadyRunningElevatedNotice = "Gamepadly Desktop 已在管理员模式下运行，请从系统托盘打开或先退出后再启动。",
            UpgradeQuitOldNotice = "检测到旧版 Gamepadly Desktop 正在运行且未能自动退出。\n\n请先右键系统托盘退出旧版，再重新运行本程序。"
        },

        [AppLanguage.ZhTw] = new UiStrings
        {
            Connected = "已連線",
            Connecting = "連線中…",
            Disconnecting = "中斷連線中…",
            Disconnected = "未連線",
            ErrorTitle = "連線異常",
            BtnConnect = "連線",
            BtnDisconnect = "中斷",
            BtnCancel = "取消",
            BtnScan = "掃描",
            BtnScanning = "掃描中…",
            MetricBattery = "電量",
            MetricRate = "回報率",
            MetricVirtual = "虛擬裝置",
            MetricGyro = "陀螺儀",
            GyroOn = "已啟用",
            GyroIdle = "待命",
            ChargingSuffix = " 充電",
            SectionConnection = "連線",
            ModeAuto = "自動",
            ModeBle = "無線 BLE",
            ModeUsb = "有線 USB",
            WirelessDeviceLabel = "無線裝置",
            WiredDeviceLabel = "有線裝置",
            NoDeviceRemembered = "自動搜尋附近控制器",
            NoUsbDeviceDetected = "未偵測到 USB-C 控制器",
            SectionBackButtons = "背鍵對應",
            BackButtonsUnmapped = "未設定",
            GripLeftLabel = "左背鍵",
            GripRightLabel = "右背鍵",
            BtnClearBackButtons = "清除對應",
            TargetNone = "未對應",
            TargetL3 = "L3（左搖桿按下）",
            TargetR3 = "R3（右搖桿按下）",
            TargetDPadUp = "十字鍵 ↑",
            TargetDPadDown = "十字鍵 ↓",
            TargetDPadLeft = "十字鍵 ←",
            TargetDPadRight = "十字鍵 →",
            TargetPlus = "+（加號）",
            TargetMinus = "-（減號）",
            TargetHome = "Home",
            TargetCapture = "擷圖鍵",
            SectionTuning = "調校",
            TuningSummaryFmt = "死區 {0:F0}% · 震動 {1:F0}%",
            StickDeadzoneLabel = "搖桿死區",
            RumbleGainLabel = "震動強度",
            BtnResetCenter = "重設搖桿中心",
            BtnResetGyro = "重設陀螺儀零偏",
            SectionSystem = "系統",
            DriverLabel = "虛擬驅動",
            DriverReady = "已就緒",
            DriverMissing = "未安裝",
            BtnInstallDriver = "一鍵安裝驅動",
            DriverDownloadingFmt = "下載中 {0}%",
            DriverDownloadingPlain = "下載中…",
            DriverVerifying = "驗證中…",
            DriverInstalling = "安裝中…",
            DriverRebootNotice = "虛擬驅動已安裝完成，請重新啟動電腦一次使其生效（之後使用與軟體更新皆免重啟）。",
            BtnRefresh = "重新整理",
            LanguageLabel = "介面語言",
            LanguageFollowSystem = "跟隨系統",
            StartWithWindowsLabel = "開機靜默啟動至系統匣",
            AutoCheckUpdatesLabel = "自動檢查更新",
            TrayOpen = "開啟主視窗",
            OnlineTestLabel = "線上控制器測試",
            TrayCheckUpdate = "檢查更新",
            TrayUpdateAvailableFmt = "更新至 v{0}…",
            TrayQuit = "結束",
            QuitAppLabel = "結束 Gamepadly Desktop",
            ReadyHint = "等待連線 Switch 2 Pro 控制器",
            ScanNotFound = "未偵測到 Switch 2 Pro 廣播，請長按控制器頂部配對鍵至指示燈閃爍後重試（若已在系統藍牙配對請先移除）。",
            BleNoAdapter = "未偵測到藍牙介面卡，請開啟藍牙、插入支援 BLE 的藍牙接收器，或改用 USB-C 有線連線。",
            BleUnsupported = "此藍牙介面卡不支援低功耗藍牙（BLE）掃描，請更換介面卡或改用 USB-C 有線連線。",
            BleRadioOff = "Windows 藍牙已關閉，請在系統設定中開啟藍牙後重試。",
            BleBlockedByPolicy = "藍牙掃描已被 Windows 隱私設定或系統原則封鎖。",
            UpdateLabel = "目前版本",
            BtnCheckUpdate = "檢查更新",
            BtnCheckingUpdate = "檢查中…",
            BtnUpdateNow = "立即更新",
            UpdateUpToDate = "已是最新",
            UpdateAvailableTagFmt = "v{0} 可用",
            UpdateDownloadingFmt = "下載中 {0}%",
            UpdateDownloadingPlain = "下載中…",
            UpdateVerifying = "驗證中…",
            UpdateRestarting = "重新啟動中…",
            UpdateConfirmSetupFmt = "發現新版本 v{0}。\n\n將從 GitHub Releases 下載並驗證 SHA-256 後啟動新版安裝程式（目前控制器連線會先安全中斷）。是否繼續？",
            UpdateConfirmSwapFmt = "發現新版本 v{0}。\n\n將從 GitHub Releases 下載並驗證 SHA-256 後自動替換並重啟（目前控制器連線會先安全中斷）。是否繼續？",
            UpdateNotifyTitleFmt = "發現新版本 v{0}",
            UpdateNotifyBody = "點擊查看並更新 Gamepadly Desktop。",
            AlreadyRunningElevatedNotice = "Gamepadly Desktop 已在系統管理員模式下執行，請從系統匣開啟或先結束後再啟動。",
            UpgradeQuitOldNotice = "偵測到舊版 Gamepadly Desktop 仍在執行且無法自動結束。\n\n請先右鍵系統匣結束舊版，再重新執行本程式。"
        },

        [AppLanguage.Ja] = new UiStrings
        {
            Connected = "接続済み",
            Connecting = "接続中…",
            Disconnecting = "切断中…",
            Disconnected = "未接続",
            ErrorTitle = "接続エラー",
            BtnConnect = "接続",
            BtnDisconnect = "切断",
            BtnCancel = "キャンセル",
            BtnScan = "スキャン",
            BtnScanning = "スキャン中…",
            MetricBattery = "バッテリー",
            MetricRate = "ポーリング",
            MetricVirtual = "仮想デバイス",
            MetricGyro = "ジャイロ",
            GyroOn = "有効",
            GyroIdle = "待機",
            ChargingSuffix = " 充電",
            SectionConnection = "接続",
            ModeAuto = "自動",
            ModeBle = "無線 BLE",
            ModeUsb = "有線 USB",
            WirelessDeviceLabel = "無線機器",
            WiredDeviceLabel = "有線機器",
            NoDeviceRemembered = "近くのコントローラーを自動検索",
            NoUsbDeviceDetected = "USB-C コントローラー未検出",
            SectionBackButtons = "背面ボタン",
            BackButtonsUnmapped = "オフ",
            GripLeftLabel = "左背面",
            GripRightLabel = "右背面",
            BtnClearBackButtons = "割り当てを解除",
            TargetNone = "割り当てなし",
            TargetL3 = "L3（Lスティック）",
            TargetR3 = "R3（Rスティック）",
            TargetDPadUp = "十字ボタン ↑",
            TargetDPadDown = "十字ボタン ↓",
            TargetDPadLeft = "十字ボタン ←",
            TargetDPadRight = "十字ボタン →",
            TargetPlus = "+ ボタン",
            TargetMinus = "- ボタン",
            TargetHome = "HOME",
            TargetCapture = "キャプチャー",
            SectionTuning = "調整",
            TuningSummaryFmt = "デッドゾーン {0:F0}% · 振動 {1:F0}%",
            StickDeadzoneLabel = "スティックデッドゾーン",
            RumbleGainLabel = "振動の強さ",
            BtnResetCenter = "スティック中心をリセット",
            BtnResetGyro = "ジャイロ補正をリセット",
            SectionSystem = "システム",
            DriverLabel = "仮想ドライバー",
            DriverReady = "準備完了",
            DriverMissing = "未インストール",
            BtnInstallDriver = "ドライバー導入",
            DriverDownloadingFmt = "ダウンロード中 {0}%",
            DriverDownloadingPlain = "ダウンロード中…",
            DriverVerifying = "検証中…",
            DriverInstalling = "インストール中…",
            DriverRebootNotice = "仮想ドライバーのインストールが完了しました。有効化するため Windows を一度再起動してください（以降のアプリ更新時は不要です）。",
            BtnRefresh = "更新",
            LanguageLabel = "言語",
            LanguageFollowSystem = "システムに従う",
            StartWithWindowsLabel = "サインイン時に最小化起動",
            AutoCheckUpdatesLabel = "アップデートを自動確認",
            TrayOpen = "メイン画面を開く",
            OnlineTestLabel = "オンライン動作テスト",
            TrayCheckUpdate = "アップデートを確認",
            TrayUpdateAvailableFmt = "v{0} に更新…",
            TrayQuit = "終了",
            QuitAppLabel = "Gamepadly Desktop を終了",
            ReadyHint = "Switch 2 Pro コントローラーの接続待機中",
            ScanNotFound = "Switch 2 Pro が見つかりませんでした。上部のシンクロボタンを長押ししてランプ点滅後に再試行してください（Windows の Bluetooth に登録済みの場合は削除してください）。",
            BleNoAdapter = "Bluetooth アダプターが見つかりません。Bluetooth を有効にするか、BLE 対応アダプターまたは USB-C で接続してください。",
            BleUnsupported = "この Bluetooth アダプターは Bluetooth LE (BLE) スキャンに非対応です。対応アダプターまたは USB-C をご利用ください。",
            BleRadioOff = "Windows の Bluetooth がオフです。設定で Bluetooth をオンにしてから再試行してください。",
            BleBlockedByPolicy = "Bluetooth スキャンが Windows のプライバシー設定またはポリシーによりブロックされています。",
            UpdateLabel = "バージョン",
            BtnCheckUpdate = "確認",
            BtnCheckingUpdate = "確認中…",
            BtnUpdateNow = "今すぐ更新",
            UpdateUpToDate = "最新です",
            UpdateAvailableTagFmt = "v{0} 利用可能",
            UpdateDownloadingFmt = "ダウンロード中 {0}%",
            UpdateDownloadingPlain = "ダウンロード中…",
            UpdateVerifying = "検証中…",
            UpdateRestarting = "再起動中…",
            UpdateConfirmSetupFmt = "新しいバージョン v{0} が利用可能です。\n\nGitHub Releases からダウンロードして SHA-256 を検証し、接続中のコントローラーを安全に切断してインストーラーを起動しますか？",
            UpdateConfirmSwapFmt = "新しいバージョン v{0} が利用可能です。\n\nGitHub Releases からダウンロードして SHA-256 を検証し、接続中のコントローラーを安全に切断して自動的に再起動しますか？",
            UpdateNotifyTitleFmt = "新しいバージョン v{0} が利用可能",
            UpdateNotifyBody = "クリックして Gamepadly Desktop を更新します。",
            AlreadyRunningElevatedNotice = "Gamepadly Desktop はすでに管理者権限で実行中です。システムトレイから開くか、終了してから再起動してください。",
            UpgradeQuitOldNotice = "古いバージョンの Gamepadly Desktop が実行中で自動終了できませんでした。\n\nシステムトレイから終了してから、このバージョンを再実行してください。"
        },

        [AppLanguage.Ko] = new UiStrings
        {
            Connected = "연결됨",
            Connecting = "연결 중…",
            Disconnecting = "연결 해제 중…",
            Disconnected = "연결 안 됨",
            ErrorTitle = "연결 오류",
            BtnConnect = "연결",
            BtnDisconnect = "해제",
            BtnCancel = "취소",
            BtnScan = "스캔",
            BtnScanning = "스캔 중…",
            MetricBattery = "배터리",
            MetricRate = "응답 속도",
            MetricVirtual = "가상 장치",
            MetricGyro = "자이로",
            GyroOn = "활성",
            GyroIdle = "대기",
            ChargingSuffix = " 충전",
            SectionConnection = "연결",
            ModeAuto = "자동",
            ModeBle = "무선 BLE",
            ModeUsb = "유선 USB",
            WirelessDeviceLabel = "무선 장치",
            WiredDeviceLabel = "유선 장치",
            NoDeviceRemembered = "주변 컨트롤러 자동 검색",
            NoUsbDeviceDetected = "USB-C 컨트롤러 미감지",
            SectionBackButtons = "백 버튼",
            BackButtonsUnmapped = "꺼짐",
            GripLeftLabel = "왼쪽 백",
            GripRightLabel = "오른쪽 백",
            BtnClearBackButtons = "매핑 초기화",
            TargetNone = "지정 안 함",
            TargetL3 = "L3 (왼쪽 스틱)",
            TargetR3 = "R3 (오른쪽 스틱)",
            TargetDPadUp = "십자키 ↑",
            TargetDPadDown = "십자키 ↓",
            TargetDPadLeft = "십자키 ←",
            TargetDPadRight = "십자키 →",
            TargetPlus = "+ (플러스)",
            TargetMinus = "- (마이너스)",
            TargetHome = "Home",
            TargetCapture = "캡처",
            SectionTuning = "보정",
            TuningSummaryFmt = "데드존 {0:F0}% · 진동 {1:F0}%",
            StickDeadzoneLabel = "스틱 데드존",
            RumbleGainLabel = "진동 세기",
            BtnResetCenter = "스틱 중심 재설정",
            BtnResetGyro = "자이로 영점 재설정",
            SectionSystem = "시스템",
            DriverLabel = "가상 드라이버",
            DriverReady = "준비됨",
            DriverMissing = "미설치",
            BtnInstallDriver = "드라이버 설치",
            DriverDownloadingFmt = "다운로드 중 {0}%",
            DriverDownloadingPlain = "다운로드 중…",
            DriverVerifying = "검증 중…",
            DriverInstalling = "설치 중…",
            DriverRebootNotice = "가상 드라이버 설치가 완료되었습니다. 적용하려면 Windows를 한 번 재시작하세요(이후 앱 업데이트에는 재시작이 필요 없습니다).",
            BtnRefresh = "새로고침",
            LanguageLabel = "언어",
            LanguageFollowSystem = "시스템 언어",
            StartWithWindowsLabel = "로그인 시 트레이로 시작",
            AutoCheckUpdatesLabel = "자동으로 업데이트 확인",
            TrayOpen = "메인 창 열기",
            OnlineTestLabel = "온라인 컨트롤러 테스트",
            TrayCheckUpdate = "업데이트 확인",
            TrayUpdateAvailableFmt = "v{0}로 업데이트…",
            TrayQuit = "종료",
            QuitAppLabel = "Gamepadly Desktop 종료",
            ReadyHint = "Switch 2 Pro 컨트롤러 연결 대기 중",
            ScanNotFound = "Switch 2 Pro가 감지되지 않았습니다. 상단 싱크 버튼을 LED가 깜박일 때까지 길게 누른 뒤 다시 시도하세요 (Windows 블루투스에 페어링되어 있다면 먼저 제거하세요).",
            BleNoAdapter = "블루투스 어댑터가 감지되지 않았습니다. 블루투스를 켜거나 BLE 어댑터 또는 USB-C를 사용하세요.",
            BleUnsupported = "현재 블루투스 어댑터는 Bluetooth LE(BLE) 스캔을 지원하지 않습니다. BLE 어댑터나 USB-C를 사용하세요.",
            BleRadioOff = "Windows 블루투스가 꺼져 있습니다. 설정에서 블루투스를 켠 뒤 다시 시도하세요.",
            BleBlockedByPolicy = "Windows 개인 정보 설정 또는 시스템 정책으로 블루투스 스캔이 차단되었습니다.",
            UpdateLabel = "버전",
            BtnCheckUpdate = "확인",
            BtnCheckingUpdate = "확인 중…",
            BtnUpdateNow = "업데이트",
            UpdateUpToDate = "최신 버전",
            UpdateAvailableTagFmt = "v{0} 사용 가능",
            UpdateDownloadingFmt = "다운로드 중 {0}%",
            UpdateDownloadingPlain = "다운로드 중…",
            UpdateVerifying = "검증 중…",
            UpdateRestarting = "재시작 중…",
            UpdateConfirmSetupFmt = "새 버전 v{0}을(를) 사용할 수 있습니다.\n\nGitHub Releases에서 다운로드 및 SHA-256 검증 후 현재 연결을 안전하게 해제하고 새 설치 프로그램을 실행할까요?",
            UpdateConfirmSwapFmt = "새 버전 v{0}을(를) 사용할 수 있습니다.\n\nGitHub Releases에서 다운로드 및 SHA-256 검증 후 현재 연결을 안전하게 해제하고 자동으로 재시작할까요?",
            UpdateNotifyTitleFmt = "새 버전 v{0} 사용 가능",
            UpdateNotifyBody = "클릭하여 Gamepadly Desktop을 업데이트하세요.",
            AlreadyRunningElevatedNotice = "Gamepadly Desktop이 이미 관리자 권한으로 실행 중입니다. 시스템 트레이에서 열거나 먼저 종료한 뒤 다시 실행하세요.",
            UpgradeQuitOldNotice = "이전 버전의 Gamepadly Desktop이 실행 중이며 자동으로 종료되지 않았습니다.\n\n시스템 트레이에서 먼저 종료한 뒤 이 버전을 다시 실행하세요."
        },

        [AppLanguage.Es] = new UiStrings
        {
            Connected = "Conectado",
            Connecting = "Conectando...",
            Disconnecting = "Desconectando...",
            Disconnected = "Desconectado",
            ErrorTitle = "Error de conexión",
            BtnConnect = "Conectar",
            BtnDisconnect = "Desconectar",
            BtnCancel = "Cancelar",
            BtnScan = "Buscar",
            BtnScanning = "Buscando...",
            MetricBattery = "Batería",
            MetricRate = "Tasa",
            MetricVirtual = "Virtual",
            MetricGyro = "Giro",
            GyroOn = "Activo",
            GyroIdle = "Espera",
            ChargingSuffix = " CRG",
            SectionConnection = "Conexión",
            ModeAuto = "Auto",
            ModeBle = "BLE sin cable",
            ModeUsb = "Cable USB",
            WirelessDeviceLabel = "Sin cable",
            WiredDeviceLabel = "Por cable",
            NoDeviceRemembered = "Detectar automáticamente",
            NoUsbDeviceDetected = "No se detecta mando USB-C",
            SectionBackButtons = "Botones traseros",
            BackButtonsUnmapped = "Desactivado",
            GripLeftLabel = "Trasero izq.",
            GripRightLabel = "Trasero der.",
            BtnClearBackButtons = "Borrar asignación",
            TargetNone = "Sin asignar",
            TargetL3 = "L3 (Stick izq.)",
            TargetR3 = "R3 (Stick der.)",
            TargetDPadUp = "Cruceta ↑",
            TargetDPadDown = "Cruceta ↓",
            TargetDPadLeft = "Cruceta ←",
            TargetDPadRight = "Cruceta →",
            TargetPlus = "+ (Más)",
            TargetMinus = "- (Menos)",
            TargetHome = "Home",
            TargetCapture = "Captura",
            SectionTuning = "Ajustes",
            TuningSummaryFmt = "Zona muerta {0:F0}% · Vibración {1:F0}%",
            StickDeadzoneLabel = "Zona muerta",
            RumbleGainLabel = "Vibración",
            BtnResetCenter = "Centrar sticks",
            BtnResetGyro = "Calibrar giroscopio",
            SectionSystem = "Sistema",
            DriverLabel = "Controlador",
            DriverReady = "Listo",
            DriverMissing = "Sin instalar",
            BtnInstallDriver = "Instalar",
            DriverDownloadingFmt = "Descargando {0}%",
            DriverDownloadingPlain = "Descargando...",
            DriverVerifying = "Verificando...",
            DriverInstalling = "Instalando...",
            DriverRebootNotice = "Controlador virtual instalado. Reinicia Windows una vez para activarlo (las actualizaciones futuras no requieren reinicio).",
            BtnRefresh = "Actualizar",
            LanguageLabel = "Idioma",
            LanguageFollowSystem = "Seguir sistema",
            StartWithWindowsLabel = "Iniciar minimizado al iniciar sesión",
            AutoCheckUpdatesLabel = "Buscar actualizaciones automáticamente",
            TrayOpen = "Abrir Gamepadly Desktop",
            OnlineTestLabel = "Probar mando online",
            TrayCheckUpdate = "Buscar actualizaciones",
            TrayUpdateAvailableFmt = "Actualizar a v{0}...",
            TrayQuit = "Salir",
            QuitAppLabel = "Salir de Gamepadly Desktop",
            ReadyHint = "Listo para Switch 2 Pro Controller",
            ScanNotFound = "No se encontró un Switch 2 Pro. Mantén pulsado el botón Sync superior hasta que parpadeen los LED (si ya estaba emparejado en Windows, elimínalo primero) e inténtalo de nuevo.",
            BleNoAdapter = "No se detectó ningún adaptador Bluetooth. Activa el Bluetooth, conecta un adaptador BLE o usa USB-C.",
            BleUnsupported = "Este adaptador Bluetooth no admite escaneo Bluetooth LE (BLE). Usa un adaptador BLE o conéctalo por USB-C.",
            BleRadioOff = "El Bluetooth de Windows está desactivado. Actívalo en Configuración de Windows e inténtalo de nuevo.",
            BleBlockedByPolicy = "El escaneo Bluetooth está bloqueado por la privacidad o directiva de Windows.",
            UpdateLabel = "Versión",
            BtnCheckUpdate = "Buscar",
            BtnCheckingUpdate = "Buscando...",
            BtnUpdateNow = "Actualizar",
            UpdateUpToDate = "Al día",
            UpdateAvailableTagFmt = "v{0} disponible",
            UpdateDownloadingFmt = "Descargando {0}%",
            UpdateDownloadingPlain = "Descargando...",
            UpdateVerifying = "Verificando...",
            UpdateRestarting = "Reiniciando...",
            UpdateConfirmSetupFmt = "La versión v{0} está disponible.\n\n¿Descargar desde GitHub Releases, verificar SHA-256, desconectar el mando actual e iniciar el nuevo instalador?",
            UpdateConfirmSwapFmt = "La versión v{0} está disponible.\n\n¿Descargar desde GitHub Releases, verificar SHA-256, desconectar el mando actual y reiniciar automáticamente?",
            UpdateNotifyTitleFmt = "Gamepadly Desktop v{0} disponible",
            UpdateNotifyBody = "Haz clic para revisar e instalar la actualización.",
            AlreadyRunningElevatedNotice = "Gamepadly Desktop ya se está ejecutando como administrador. Ábrelo o ciérralo desde la bandeja del sistema primero.",
            UpgradeQuitOldNotice = "Una versión anterior de Gamepadly Desktop sigue en ejecución.\n\nCiérrala primero desde la bandeja del sistema y vuelve a abrir esta versión."
        },

        [AppLanguage.Pt] = new UiStrings
        {
            Connected = "Conectado",
            Connecting = "Conectando...",
            Disconnecting = "Desconectando...",
            Disconnected = "Desconectado",
            ErrorTitle = "Erro de conexão",
            BtnConnect = "Conectar",
            BtnDisconnect = "Desconectar",
            BtnCancel = "Cancelar",
            BtnScan = "Buscar",
            BtnScanning = "Buscando...",
            MetricBattery = "Bateria",
            MetricRate = "Taxa",
            MetricVirtual = "Virtual",
            MetricGyro = "Giro",
            GyroOn = "Ativo",
            GyroIdle = "Espera",
            ChargingSuffix = " CRG",
            SectionConnection = "Conexão",
            ModeAuto = "Auto",
            ModeBle = "Sem fio BLE",
            ModeUsb = "Cabo USB",
            WirelessDeviceLabel = "Sem fio",
            WiredDeviceLabel = "Com fio",
            NoDeviceRemembered = "Descobrir automaticamente",
            NoUsbDeviceDetected = "Nenhum controle USB-C detectado",
            SectionBackButtons = "Botões traseiros",
            BackButtonsUnmapped = "Desativado",
            GripLeftLabel = "Traseiro esq.",
            GripRightLabel = "Traseiro dir.",
            BtnClearBackButtons = "Limpar mapeamento",
            TargetNone = "Sem função",
            TargetL3 = "L3 (Analógico esq.)",
            TargetR3 = "R3 (Analógico dir.)",
            TargetDPadUp = "Direcional ↑",
            TargetDPadDown = "Direcional ↓",
            TargetDPadLeft = "Direcional ←",
            TargetDPadRight = "Direcional →",
            TargetPlus = "+ (Mais)",
            TargetMinus = "- (Menos)",
            TargetHome = "Home",
            TargetCapture = "Captura",
            SectionTuning = "Ajustes",
            TuningSummaryFmt = "Zona morta {0:F0}% · Vibração {1:F0}%",
            StickDeadzoneLabel = "Zona morta",
            RumbleGainLabel = "Vibração",
            BtnResetCenter = "Centralizar sticks",
            BtnResetGyro = "Zerar giroscópio",
            SectionSystem = "Sistema",
            DriverLabel = "Driver virtual",
            DriverReady = "Pronto",
            DriverMissing = "Não instalado",
            BtnInstallDriver = "Instalar",
            DriverDownloadingFmt = "Baixando {0}%",
            DriverDownloadingPlain = "Baixando...",
            DriverVerifying = "Verificando...",
            DriverInstalling = "Instalando...",
            DriverRebootNotice = "Driver virtual instalado. Reinicie o Windows uma vez para ativá-lo (atualizações futuras não exigem reinício).",
            BtnRefresh = "Atualizar",
            LanguageLabel = "Idioma",
            LanguageFollowSystem = "Seguir sistema",
            StartWithWindowsLabel = "Iniciar minimizado no login",
            AutoCheckUpdatesLabel = "Verificar atualizações automaticamente",
            TrayOpen = "Abrir Gamepadly Desktop",
            OnlineTestLabel = "Testar controle online",
            TrayCheckUpdate = "Verificar atualizações",
            TrayUpdateAvailableFmt = "Atualizar para v{0}...",
            TrayQuit = "Sair",
            QuitAppLabel = "Sair do Gamepadly Desktop",
            ReadyHint = "Pronto para Switch 2 Pro Controller",
            ScanNotFound = "Nenhum Switch 2 Pro encontrado. Segure o botão Sync superior até os LEDs piscarem (se já estiver pareado no Windows, remova-o antes) e tente novamente.",
            BleNoAdapter = "Nenhum adaptador Bluetooth detectado. Ative o Bluetooth, conecte um adaptador BLE ou use USB-C.",
            BleUnsupported = "Este adaptador Bluetooth não oferece suporte a Bluetooth LE (BLE). Use um adaptador BLE ou conecte via USB-C.",
            BleRadioOff = "O Bluetooth do Windows está desativado. Ative o Bluetooth nas Configurações do Windows e tente novamente.",
            BleBlockedByPolicy = "A busca Bluetooth está bloqueada pelas configurações de privacidade ou política do Windows.",
            UpdateLabel = "Versão",
            BtnCheckUpdate = "Verificar",
            BtnCheckingUpdate = "Verificando...",
            BtnUpdateNow = "Atualizar",
            UpdateUpToDate = "Atualizado",
            UpdateAvailableTagFmt = "v{0} disponível",
            UpdateDownloadingFmt = "Baixando {0}%",
            UpdateDownloadingPlain = "Baixando...",
            UpdateVerifying = "Verificando...",
            UpdateRestarting = "Reiniciando...",
            UpdateConfirmSetupFmt = "A versão v{0} está disponível.\n\nBaixar do GitHub Releases, verificar SHA-256, desconectar o controle ativo e iniciar o novo instalador?",
            UpdateConfirmSwapFmt = "A versão v{0} está disponível.\n\nBaixar do GitHub Releases, verificar SHA-256, desconectar o controle ativo e reiniciar automaticamente?",
            UpdateNotifyTitleFmt = "Gamepadly Desktop v{0} disponível",
            UpdateNotifyBody = "Clique para revisar e instalar a atualização.",
            AlreadyRunningElevatedNotice = "O Gamepadly Desktop já está em execução como administrador. Abra ou encerre pela bandeja do sistema primeiro.",
            UpgradeQuitOldNotice = "Uma instância anterior do Gamepadly Desktop ainda está em execução.\n\nEncerre-a primeiro pela bandeja do sistema e execute esta versão novamente."
        },

        [AppLanguage.De] = new UiStrings
        {
            Connected = "Verbunden",
            Connecting = "Verbindet...",
            Disconnecting = "Trennt...",
            Disconnected = "Getrennt",
            ErrorTitle = "Verbindungsfehler",
            BtnConnect = "Verbinden",
            BtnDisconnect = "Trennen",
            BtnCancel = "Abbrechen",
            BtnScan = "Suchen",
            BtnScanning = "Sucht...",
            MetricBattery = "Akku",
            MetricRate = "Rate",
            MetricVirtual = "Virtuell",
            MetricGyro = "Gyro",
            GyroOn = "Aktiv",
            GyroIdle = "Bereit",
            ChargingSuffix = " LÄDT",
            SectionConnection = "Verbindung",
            ModeAuto = "Auto",
            ModeBle = "Funk BLE",
            ModeUsb = "USB-Kabel",
            WirelessDeviceLabel = "Funk",
            WiredDeviceLabel = "Kabel",
            NoDeviceRemembered = "Automatisch suchen",
            NoUsbDeviceDetected = "Kein USB-C-Controller erkannt",
            SectionBackButtons = "Rückseiten-Tasten",
            BackButtonsUnmapped = "Aus",
            GripLeftLabel = "Hinten links",
            GripRightLabel = "Hinten rechts",
            BtnClearBackButtons = "Belegung löschen",
            TargetNone = "Nicht belegt",
            TargetL3 = "L3 (Linker Stick)",
            TargetR3 = "R3 (Rechter Stick)",
            TargetDPadUp = "Steuerkreuz ↑",
            TargetDPadDown = "Steuerkreuz ↓",
            TargetDPadLeft = "Steuerkreuz ←",
            TargetDPadRight = "Steuerkreuz →",
            TargetPlus = "+ (Plus)",
            TargetMinus = "- (Minus)",
            TargetHome = "Home",
            TargetCapture = "Aufnahme",
            SectionTuning = "Feinabstimmung",
            TuningSummaryFmt = "Totzone {0:F0}% · Vibration {1:F0}%",
            StickDeadzoneLabel = "Totzone",
            RumbleGainLabel = "Vibration",
            BtnResetCenter = "Sticks zentrieren",
            BtnResetGyro = "Gyro kalibrieren",
            SectionSystem = "System",
            DriverLabel = "Virt. Treiber",
            DriverReady = "Bereit",
            DriverMissing = "Nicht installiert",
            BtnInstallDriver = "Installieren",
            DriverDownloadingFmt = "Lädt {0}%",
            DriverDownloadingPlain = "Lädt...",
            DriverVerifying = "Prüft...",
            DriverInstalling = "Installiert...",
            DriverRebootNotice = "Virtueller Treiber installiert. Bitte Windows einmal neu starten, um ihn zu aktivieren (künftige App-Updates benötigen keinen Neustart).",
            BtnRefresh = "Prüfen",
            LanguageLabel = "Sprache",
            LanguageFollowSystem = "Systemsprache",
            StartWithWindowsLabel = "Minimiert bei Anmeldung starten",
            AutoCheckUpdatesLabel = "Automatisch nach Updates suchen",
            TrayOpen = "Gamepadly Desktop öffnen",
            OnlineTestLabel = "Online-Controller-Test",
            TrayCheckUpdate = "Nach Updates suchen",
            TrayUpdateAvailableFmt = "Auf v{0} aktualisieren...",
            TrayQuit = "Beenden",
            QuitAppLabel = "Gamepadly Desktop beenden",
            ReadyHint = "Bereit für Switch 2 Pro Controller",
            ScanNotFound = "Kein Switch 2 Pro gefunden. Obere Sync-Taste gedrückt halten, bis die LEDs blinken (falls bereits in Windows gekoppelt, zuerst entfernen) und erneut versuchen.",
            BleNoAdapter = "Kein Bluetooth-Adapter erkannt. Bluetooth aktivieren, einen BLE-Adapter anschließen oder USB-C verwenden.",
            BleUnsupported = "Dieser Bluetooth-Adapter unterstützt kein Bluetooth LE (BLE). Bitte einen BLE-Adapter oder USB-C verwenden.",
            BleRadioOff = "Windows-Bluetooth ist deaktiviert. Bluetooth in den Windows-Einstellungen einschalten und erneut versuchen.",
            BleBlockedByPolicy = "Bluetooth-Suche wird durch Windows-Datenschutz oder Systemrichtlinien blockiert.",
            UpdateLabel = "Version",
            BtnCheckUpdate = "Prüfen",
            BtnCheckingUpdate = "Prüft...",
            BtnUpdateNow = "Aktualisieren",
            UpdateUpToDate = "Aktuell",
            UpdateAvailableTagFmt = "v{0} verfügbar",
            UpdateDownloadingFmt = "Lädt {0}%",
            UpdateDownloadingPlain = "Lädt...",
            UpdateVerifying = "Prüft...",
            UpdateRestarting = "Startet neu...",
            UpdateConfirmSetupFmt = "Version v{0} ist verfügbar.\n\nVon GitHub Releases herunterladen, SHA-256 prüfen, aktiven Controller trennen und neues Setup starten?",
            UpdateConfirmSwapFmt = "Version v{0} ist verfügbar.\n\nVon GitHub Releases herunterladen, SHA-256 prüfen, aktiven Controller trennen und automatisch neu starten?",
            UpdateNotifyTitleFmt = "Gamepadly Desktop v{0} verfügbar",
            UpdateNotifyBody = "Klicken, um das Update zu prüfen und zu installieren.",
            AlreadyRunningElevatedNotice = "Gamepadly Desktop läuft bereits mit Administratorrechten. Bitte zuerst über das Infobereich-Symbol öffnen oder beenden.",
            UpgradeQuitOldNotice = "Eine ältere Instanz von Gamepadly Desktop läuft noch.\n\nBitte zuerst im Infobereich beenden und diese Version erneut starten."
        },

        [AppLanguage.Fr] = new UiStrings
        {
            Connected = "Connecté",
            Connecting = "Connexion...",
            Disconnecting = "Déconnexion...",
            Disconnected = "Déconnecté",
            ErrorTitle = "Erreur de connexion",
            BtnConnect = "Connecter",
            BtnDisconnect = "Déconnecter",
            BtnCancel = "Annuler",
            BtnScan = "Scanner",
            BtnScanning = "Scan...",
            MetricBattery = "Batterie",
            MetricRate = "Fréq.",
            MetricVirtual = "Virtuel",
            MetricGyro = "Gyro",
            GyroOn = "Actif",
            GyroIdle = "Veille",
            ChargingSuffix = " CHG",
            SectionConnection = "Connexion",
            ModeAuto = "Auto",
            ModeBle = "Sans fil BLE",
            ModeUsb = "USB filaire",
            WirelessDeviceLabel = "Sans fil",
            WiredDeviceLabel = "Filaire",
            NoDeviceRemembered = "Détection automatique",
            NoUsbDeviceDetected = "Aucune manette USB-C détectée",
            SectionBackButtons = "Boutons arrière",
            BackButtonsUnmapped = "Désactivé",
            GripLeftLabel = "Arrière gauche",
            GripRightLabel = "Arrière droit",
            BtnClearBackButtons = "Réinitialiser",
            TargetNone = "Non assigné",
            TargetL3 = "L3 (Stick gauche)",
            TargetR3 = "R3 (Stick droit)",
            TargetDPadUp = "Croix ↑",
            TargetDPadDown = "Croix ↓",
            TargetDPadLeft = "Croix ←",
            TargetDPadRight = "Croix →",
            TargetPlus = "+ (Plus)",
            TargetMinus = "- (Moins)",
            TargetHome = "Home",
            TargetCapture = "Capture",
            SectionTuning = "Réglages",
            TuningSummaryFmt = "Zone morte {0:F0}% · Vibration {1:F0}%",
            StickDeadzoneLabel = "Zone morte",
            RumbleGainLabel = "Vibration",
            BtnResetCenter = "Centrer les sticks",
            BtnResetGyro = "Calibrer le gyro",
            SectionSystem = "Système",
            DriverLabel = "Pilote virtuel",
            DriverReady = "Prêt",
            DriverMissing = "Non installé",
            BtnInstallDriver = "Installer",
            DriverDownloadingFmt = "Téléch. {0}%",
            DriverDownloadingPlain = "Téléch...",
            DriverVerifying = "Vérif...",
            DriverInstalling = "Installation...",
            DriverRebootNotice = "Pilote virtuel installé. Veuillez redémarrer Windows une fois pour l'activer (les futures mises à jour ne nécessitent aucun redémarrage).",
            BtnRefresh = "Actualiser",
            LanguageLabel = "Langue",
            LanguageFollowSystem = "Langue système",
            StartWithWindowsLabel = "Démarrer réduit à la session",
            AutoCheckUpdatesLabel = "Mises à jour automatiques",
            TrayOpen = "Ouvrir Gamepadly Desktop",
            OnlineTestLabel = "Tester la manette en ligne",
            TrayCheckUpdate = "Vérifier les mises à jour",
            TrayUpdateAvailableFmt = "Mettre à jour vers v{0}...",
            TrayQuit = "Quitter",
            QuitAppLabel = "Quitter Gamepadly Desktop",
            ReadyHint = "Prêt pour la manette Switch 2 Pro",
            ScanNotFound = "Aucune Switch 2 Pro détectée. Maintenez le bouton Sync en haut jusqu'au clignotement des voyants (supprimez-la du Bluetooth Windows si déjà appairée) puis réessayez.",
            BleNoAdapter = "Aucun adaptateur Bluetooth détecté. Activez le Bluetooth, branchez un adaptateur BLE ou utilisez USB-C.",
            BleUnsupported = "Cet adaptateur Bluetooth ne prend pas en charge le Bluetooth LE (BLE). Utilisez un adaptateur BLE ou USB-C.",
            BleRadioOff = "Le Bluetooth Windows est désactivé. Activez-le dans les paramètres Windows puis réessayez.",
            BleBlockedByPolicy = "L'analyse Bluetooth est bloquée par les paramètres de confidentialité ou la stratégie Windows.",
            UpdateLabel = "Version",
            BtnCheckUpdate = "Vérifier",
            BtnCheckingUpdate = "Vérif...",
            BtnUpdateNow = "Mettre à jour",
            UpdateUpToDate = "À jour",
            UpdateAvailableTagFmt = "v{0} disponible",
            UpdateDownloadingFmt = "Téléch. {0}%",
            UpdateDownloadingPlain = "Téléch...",
            UpdateVerifying = "Vérif...",
            UpdateRestarting = "Redémarrage...",
            UpdateConfirmSetupFmt = "La version v{0} est disponible.\n\nTélécharger depuis GitHub Releases, vérifier SHA-256, déconnecter la manette active et lancer le nouvel installateur ?",
            UpdateConfirmSwapFmt = "La version v{0} est disponible.\n\nTélécharger depuis GitHub Releases, vérifier SHA-256, déconnecter la manette active et redémarrer automatiquement ?",
            UpdateNotifyTitleFmt = "Gamepadly Desktop v{0} disponible",
            UpdateNotifyBody = "Cliquez pour vérifier et installer la mise à jour.",
            AlreadyRunningElevatedNotice = "Gamepadly Desktop s'exécute déjà en mode administrateur. Ouvrez-le ou quittez-le d'abord depuis la zone de notification.",
            UpgradeQuitOldNotice = "Une ancienne instance de Gamepadly Desktop est toujours active.\n\nVeuillez d'abord la quitter depuis la zone de notification, puis relancer cette version."
        },

        [AppLanguage.Ru] = new UiStrings
        {
            Connected = "Подключено",
            Connecting = "Подключение…",
            Disconnecting = "Отключение…",
            Disconnected = "Отключено",
            ErrorTitle = "Ошибка подключения",
            BtnConnect = "Подключить",
            BtnDisconnect = "Отключить",
            BtnCancel = "Отмена",
            BtnScan = "Поиск",
            BtnScanning = "Поиск…",
            MetricBattery = "Заряд",
            MetricRate = "Частота",
            MetricVirtual = "Вирт.",
            MetricGyro = "Гиро",
            GyroOn = "Вкл.",
            GyroIdle = "Ожид.",
            ChargingSuffix = " ЗАР",
            SectionConnection = "Подключение",
            ModeAuto = "Авто",
            ModeBle = "Bluetooth",
            ModeUsb = "Кабель USB",
            WirelessDeviceLabel = "Bluetooth",
            WiredDeviceLabel = "Кабель",
            NoDeviceRemembered = "Автопоиск поблизости",
            NoUsbDeviceDetected = "Геймпад USB-C не обнаружен",
            SectionBackButtons = "Задние кнопки",
            BackButtonsUnmapped = "Выкл.",
            GripLeftLabel = "Левая задняя",
            GripRightLabel = "Правая задняя",
            BtnClearBackButtons = "Сбросить",
            TargetNone = "Не назначено",
            TargetL3 = "L3 (Левый стик)",
            TargetR3 = "R3 (Правый стик)",
            TargetDPadUp = "Крестовина ↑",
            TargetDPadDown = "Крестовина ↓",
            TargetDPadLeft = "Крестовина ←",
            TargetDPadRight = "Крестовина →",
            TargetPlus = "+ (Плюс)",
            TargetMinus = "- (Минус)",
            TargetHome = "Home",
            TargetCapture = "Снимок",
            SectionTuning = "Настройка",
            TuningSummaryFmt = "Мёртвая зона {0:F0}% · Вибрация {1:F0}%",
            StickDeadzoneLabel = "Мёртвая зона",
            RumbleGainLabel = "Вибрация",
            BtnResetCenter = "Центр стиков",
            BtnResetGyro = "Калибровка гиро",
            SectionSystem = "Система",
            DriverLabel = "Вирт. драйвер",
            DriverReady = "Готов",
            DriverMissing = "Не установлен",
            BtnInstallDriver = "Установить",
            DriverDownloadingFmt = "Загрузка {0}%",
            DriverDownloadingPlain = "Загрузка…",
            DriverVerifying = "Проверка…",
            DriverInstalling = "Установка…",
            DriverRebootNotice = "Виртуальный драйвер установлен. Перезагрузите Windows один раз для активации (дальнейшие обновления не требуют перезагрузки).",
            BtnRefresh = "Обновить",
            LanguageLabel = "Язык",
            LanguageFollowSystem = "Язык системы",
            StartWithWindowsLabel = "Запуск свёрнутым при входе",
            AutoCheckUpdatesLabel = "Проверять обновления автоматически",
            TrayOpen = "Открыть Gamepadly Desktop",
            OnlineTestLabel = "Онлайн-тест геймпада",
            TrayCheckUpdate = "Проверить обновления",
            TrayUpdateAvailableFmt = "Обновить до v{0}…",
            TrayQuit = "Выход",
            QuitAppLabel = "Выйти из Gamepadly Desktop",
            ReadyHint = "Ожидание Switch 2 Pro Controller",
            ScanNotFound = "Switch 2 Pro не найден. Удерживайте верхнюю кнопку Sync до мигания индикаторов (если уже сопряжён в Windows, сначала удалите) и повторите попытку.",
            BleNoAdapter = "Адаптер Bluetooth не найден. Включите Bluetooth, подключите адаптер BLE или используйте USB-C.",
            BleUnsupported = "Этот адаптер Bluetooth не поддерживает Bluetooth LE (BLE). Используйте адаптер BLE или подключение по USB-C.",
            BleRadioOff = "Bluetooth в Windows отключён. Включите Bluetooth в параметрах Windows и повторите попытку.",
            BleBlockedByPolicy = "Поиск Bluetooth заблокирован настройками конфиденциальности или политикой Windows.",
            UpdateLabel = "Версия",
            BtnCheckUpdate = "Проверить",
            BtnCheckingUpdate = "Проверка…",
            BtnUpdateNow = "Обновить",
            UpdateUpToDate = "Актуально",
            UpdateAvailableTagFmt = "Доступна v{0}",
            UpdateDownloadingFmt = "Загрузка {0}%",
            UpdateDownloadingPlain = "Загрузка…",
            UpdateVerifying = "Проверка…",
            UpdateRestarting = "Перезапуск…",
            UpdateConfirmSetupFmt = "Доступна версия v{0}.\n\nСкачать с GitHub Releases, проверить SHA-256, безопасно отключить геймпад и запустить новый установщик?",
            UpdateConfirmSwapFmt = "Доступна версия v{0}.\n\nСкачать с GitHub Releases, проверить SHA-256, безопасно отключить геймпад и перезапустить приложение?",
            UpdateNotifyTitleFmt = "Доступна версия v{0}",
            UpdateNotifyBody = "Нажмите, чтобы установить обновление Gamepadly Desktop.",
            AlreadyRunningElevatedNotice = "Gamepadly Desktop уже запущен от имени администратора. Сначала откройте или закройте его через значок в трее.",
            UpgradeQuitOldNotice = "Предыдущая версия Gamepadly Desktop всё ещё работает.\n\nЗакройте её через значок в трее, затем запустите эту версию снова."
        }
    };
}
