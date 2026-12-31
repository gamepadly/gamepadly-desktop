using System.Globalization;
using Gamepadly.Desktop.Core.Model;
using Gamepadly.Desktop.Core.PairingGuide;
using Gamepadly.Desktop.Windows.Settings;
using Gamepadly.Desktop.Platform.Transport;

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

internal sealed record OutputProfileChoice(VirtualOutputProfile Profile, string Label, string? Group = null, string Hint = "")
{
    public override string ToString() => Label + Hint;
}

internal sealed record FaceButtonLayoutChoice(FaceButtonLayout Layout, string Label)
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
        public required string UnpairedTag { get; init; }
        public required string PairingPro1Status { get; init; }

        public required string OutputLabel { get; init; }
        public required string OutputXbox360 { get; init; }
        public required string OutputSwitchPro { get; init; }
        public required string OutputSeparateGroup { get; init; }
        public required string OutputCombinedGroup { get; init; }
        public required string OutputEmulatorHint { get; init; }
        public required string FaceLayoutLabel { get; init; }
        public required string FaceLayoutXbox { get; init; }
        public required string FaceLayoutNintendo { get; init; }
        public required string AntiCheatAutoPauseLabel { get; init; }
        public required string AntiCheatAutoPauseTooltipFmt { get; init; }
        public required string Pro1BluetoothHint { get; init; }
        public required string Pro1RePairSelectionRequired { get; init; }
        public required string Pro1ConflictHintFmt { get; init; }
        public required string Pro1BluetoothConflictHintFmt { get; init; }
        public required string AntiCheatPausedHintFmt { get; init; }

        public required string SectionBackButtons { get; init; }
        public required string BackButtonsUnmapped { get; init; }
        public required string GripLeftLabel { get; init; }
        public required string GripRightLabel { get; init; }
        public required string CButtonLabel { get; init; }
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
        public required string JoyCon2OpticalMouseLabel { get; init; }
        public required string JoyCon2MouseActiveTag { get; init; }
        public required string JoyCon2SidewaysModeLabel { get; init; }
        public required string JoyCon2MouseSpeedLabel { get; init; }
        public required string BtnResetCenter { get; init; }
        public required string BtnResetGyro { get; init; }
        public required string BtnResetTuningDefaults { get; init; }
        public required string ResetCenterTooltip { get; init; }
        public required string ResetGyroTooltip { get; init; }

        public required string SectionSystem { get; init; }
        public required string SettingsTitle { get; init; }
        public required string BackTooltip { get; init; }
        public required string SettingsGroupProtection { get; init; }
        public required string SettingsGroupGeneral { get; init; }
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
        public required string ScanningHint { get; init; }
        public required string ScanningModelFmt { get; init; }
        public required string ScanModelNotFoundFmt { get; init; }
        public required string ScanningFoundCompanionFmt { get; init; }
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

        public required string GuidePro2Wireless { get; init; }
        public required string GuidePro2Usb { get; init; }
        public required string GuideJoyCon2Wireless { get; init; }
        public required string GuideJoyCon2UsbNote { get; init; }
        public required string GuidePro1Wireless { get; init; }
        public required string GuidePro1Usb { get; init; }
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

    public static IReadOnlyList<OutputProfileChoice> GetOutputProfileChoices(ControllerKind kind)
    {
        string? combined = kind == ControllerKind.JoyCon2Pair ? S.OutputCombinedGroup : null;
        var pro2 = new OutputProfileChoice(VirtualOutputProfile.Switch2Pro, "Switch 2 Pro", combined);
        var pro1 = new OutputProfileChoice(VirtualOutputProfile.SwitchPro1, S.OutputSwitchPro, combined);
        var xbox = new OutputProfileChoice(VirtualOutputProfile.Xbox360, S.OutputXbox360, combined);
        return kind switch
        {
            ControllerKind.JoyCon2Pair => [
                new(VirtualOutputProfile.JoyCon2, "Joy-Con 2", S.OutputSeparateGroup),
                new(VirtualOutputProfile.JoyCon1, "Joy-Con", S.OutputSeparateGroup, S.OutputEmulatorHint),
                pro2, pro1, xbox],
            ControllerKind.Switch2Pro => [pro2, pro1, xbox],
            _ => [xbox, pro1]
        };
    }

    public static IReadOnlyList<FaceButtonLayoutChoice> GetFaceButtonLayoutChoices() =>
    [
        new(FaceButtonLayout.PositionalXbox, S.FaceLayoutXbox),
        new(FaceButtonLayout.LiteralNintendo, S.FaceLayoutNintendo)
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

    public static string AppTitle => "Gamepadly";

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
    public static string UnpairedTag => S.UnpairedTag;
    public static string PairingPro1Status => S.PairingPro1Status;

    public static string OutputLabel => S.OutputLabel;
    public static string FaceLayoutLabel => S.FaceLayoutLabel;
    public static string AntiCheatAutoPauseLabel => S.AntiCheatAutoPauseLabel;
    public static string FormatAntiCheatAutoPauseTooltip(string games) =>
        string.Format(CultureInfo.InvariantCulture, S.AntiCheatAutoPauseTooltipFmt, games);
    public static string Pro1BluetoothHint => S.Pro1BluetoothHint;
    public static string Pro1RePairSelectionRequired => S.Pro1RePairSelectionRequired;
    public static string FormatPro1ConflictHint(string appList) =>
        string.Format(CultureInfo.InvariantCulture, S.Pro1ConflictHintFmt, appList);
    public static string FormatPro1BluetoothConflictHint(string appList) =>
        string.Format(CultureInfo.InvariantCulture, S.Pro1BluetoothConflictHintFmt, appList);
    public static string FormatAntiCheatPausedHint(string processName) =>
        string.Format(CultureInfo.InvariantCulture, S.AntiCheatPausedHintFmt, processName);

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

        var parts = new List<string>(3);
        if (clean.GripLeft != BackButtonTarget.None) parts.Add($"GL→{BackButtonMapping.ToShortSymbol(clean.GripLeft)}");
        if (clean.GripRight != BackButtonTarget.None) parts.Add($"GR→{BackButtonMapping.ToShortSymbol(clean.GripRight)}");
        if (clean.CButton != BackButtonTarget.None) parts.Add($"C→{BackButtonMapping.ToShortSymbol(clean.CButton)}");
        return string.Join(" · ", parts);
    }

    public static string SectionBackButtons => S.SectionBackButtons;
    public static string BackButtonsUnmapped => S.BackButtonsUnmapped;
    public static string GripLeftLabel => S.GripLeftLabel;
    public static string GripRightLabel => S.GripRightLabel;
    public static string CButtonLabel => S.CButtonLabel;
    public static string BtnClearBackButtons => S.BtnClearBackButtons;

    public static string SectionTuning => S.SectionTuning;
    public static string TuningSummary(double deadzonePct, double rumblePct) =>
        string.Format(CultureInfo.InvariantCulture, S.TuningSummaryFmt, deadzonePct, rumblePct);
    public static string StickDeadzoneLabel => S.StickDeadzoneLabel;
    public static string RumbleGainLabel => S.RumbleGainLabel;
    public static string JoyCon2OpticalMouseLabel => S.JoyCon2OpticalMouseLabel;
    public static string JoyCon2MouseActiveTag => S.JoyCon2MouseActiveTag;
    public static string JoyCon2SidewaysModeLabel => S.JoyCon2SidewaysModeLabel;
    public static string JoyCon2MouseSpeedLabel => S.JoyCon2MouseSpeedLabel;
    public static string BtnResetCenter => S.BtnResetCenter;
    public static string BtnResetGyro => S.BtnResetGyro;
    public static string BtnResetTuningDefaults => S.BtnResetTuningDefaults;
    public static string ResetCenterTooltip => S.ResetCenterTooltip;
    public static string ResetGyroTooltip => S.ResetGyroTooltip;

    public static string SectionSystem => S.SectionSystem;
    public static string SettingsTitle => S.SettingsTitle;
    public static string BackTooltip => S.BackTooltip;
    public static string SettingsGroupProtection => S.SettingsGroupProtection;
    public static string SettingsGroupGeneral => S.SettingsGroupGeneral;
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
    public static string OnlineTestUrl => ActiveLanguage switch
    {
        AppLanguage.ZhCn or AppLanguage.ZhTw => "https://gamepadly.com/zh/",
        AppLanguage.Ja => "https://gamepadly.com/ja/",
        _ => "https://gamepadly.com/"
    };
    public static string TrayCheckUpdate => S.TrayCheckUpdate;
    public static string TrayUpdateAvailable(string version) =>
        string.Format(CultureInfo.InvariantCulture, S.TrayUpdateAvailableFmt, version);
    public static string TrayQuit => S.TrayQuit;
    public static string QuitAppLabel => S.QuitAppLabel;
    public static string ReadyHint => S.ReadyHint;
    public static string FormatScanningHint(WirelessScanTarget target) => target.ModelName is { } name
        ? string.Format(CultureInfo.InvariantCulture, S.ScanningModelFmt, name)
        : S.ScanningHint;
    public static string FormatScanningFoundCompanion(string foundName) =>
        string.Format(CultureInfo.InvariantCulture, S.ScanningFoundCompanionFmt, foundName);
    public static string FormatScanNotFound(WirelessScanTarget target) => target.ModelName is { } name
        ? string.Format(CultureInfo.InvariantCulture, S.ScanModelNotFoundFmt, name)
        : S.ScanNotFound;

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

    public static string GuideJoyCon2UsbTooltip => S.GuideJoyCon2UsbNote;

    public static string FormatPairingGuideCaption(PairingControllerModel model, PairingDemoMode mode) =>
        (model, mode) switch
        {
            (PairingControllerModel.Switch2Pro, PairingDemoMode.WiredUsb) => S.GuidePro2Usb,
            (PairingControllerModel.Switch2Pro, _) => S.GuidePro2Wireless,
            (PairingControllerModel.JoyCon2, PairingDemoMode.WiredUsb) => S.GuideJoyCon2UsbNote,
            (PairingControllerModel.JoyCon2, _) => S.GuideJoyCon2Wireless,
            (PairingControllerModel.Switch1Pro, PairingDemoMode.WiredUsb) => S.GuidePro1Usb,
            _ => S.GuidePro1Wireless
        };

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
            ModeBle = "Wireless",
            ModeUsb = "Wired USB",
            WirelessDeviceLabel = "Controller",
            WiredDeviceLabel = "Wired",
            NoDeviceRemembered = "Auto-discover nearby",
            NoUsbDeviceDetected = "No USB-C controller detected",
            UnpairedTag = "Pair",
            PairingPro1Status = "Pairing Switch Pro (Bluetooth)...",
            OutputLabel = "Output Mode",
            OutputXbox360 = "Xbox 360 (XInput)",
            OutputSwitchPro = "Switch Pro",
            OutputSeparateGroup = "Separate controllers",
            OutputCombinedGroup = "Combined controller",
            OutputEmulatorHint = " (for emulators)",
            FaceLayoutLabel = "ABXY Layout",
            FaceLayoutXbox = "Xbox (B→A)",
            FaceLayoutNintendo = "Nintendo (A→A)",
            AntiCheatAutoPauseLabel = "Auto-release for anti-cheat",
            AntiCheatAutoPauseTooltipFmt = "Automatically disconnects the virtual controller when {0} launches.",
            Pro1BluetoothHint = "Pairing Switch Pro with your PC replaces its console pairing. Use USB-C to keep it.",
            Pro1RePairSelectionRequired = "To pair again, select the Switch Pro marked SYNC in the scan results.",
            Pro1ConflictHintFmt = "{0} detected. Disconnect for native Switch Pro input to avoid double input.",
            Pro1BluetoothConflictHintFmt = "{0} detected. Disconnect, then press any button to wake Switch Pro natively and avoid double input.",
            AntiCheatPausedHintFmt = "Paused for {0}: virtual controller safely released.",
            SectionBackButtons = "Extra Buttons",
            BackButtonsUnmapped = "Off",
            GripLeftLabel = "Left Back",
            GripRightLabel = "Right Back",
            CButtonLabel = "C Button",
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
            TargetCapture = "Capture (Switch Pro only)",
            SectionTuning = "Tuning",
            TuningSummaryFmt = "Deadzone {0:F0}% · Rumble {1:F0}%",
            StickDeadzoneLabel = "Stick Deadzone",
            RumbleGainLabel = "Rumble Strength",
            JoyCon2OpticalMouseLabel = "Optical Mouse",
            JoyCon2MouseActiveTag = "Active",
            JoyCon2SidewaysModeLabel = "Horizontal Grip",
            JoyCon2MouseSpeedLabel = "Mouse Speed",
            BtnResetCenter = "Reset Stick Center",
            BtnResetGyro = "Zero Gyro Bias",
            BtnResetTuningDefaults = "Reset Defaults",
            ResetCenterTooltip = "Release both sticks and click to recapture resting center in memory (never writes controller firmware).",
            ResetGyroTooltip = "Leave the controller flat and still for about 2 seconds to recalibrate the gyro.",
            SectionSystem = "System",
            SettingsTitle = "Settings",
            BackTooltip = "Back",
            SettingsGroupProtection = "Protection",
            SettingsGroupGeneral = "General",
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
            TrayOpen = "Open Gamepadly",
            OnlineTestLabel = "Online Controller Test",
            TrayCheckUpdate = "Check for Updates",
            TrayUpdateAvailableFmt = "Update to v{0}...",
            TrayQuit = "Quit",
            QuitAppLabel = "Quit Gamepadly",
            ReadyHint = "Ready for Switch Pro / Joy-Con 2",
            ScanningHint = "Scanning Bluetooth... Hold the sync button until LEDs flash",
            ScanningModelFmt = "Looking for {0}…",
            ScanModelNotFoundFmt = "{0} not found. Hold the sync button until the LEDs flash and try again.",
            ScanningFoundCompanionFmt = "Found {0}, waiting for the other side...",
            ScanNotFound = "No Switch Pro or Joy-Con 2 found. Hold the sync button until the LEDs flash and retry (remove Switch 2 controllers from Windows Bluetooth if previously paired).",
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
            UpdateNotifyTitleFmt = "Gamepadly v{0} available",
            UpdateNotifyBody = "Click to review and install the update.",
            AlreadyRunningElevatedNotice = "Gamepadly is already running in elevated mode. Open or quit it from the system tray first.",
            UpgradeQuitOldNotice = "An older instance of Gamepadly is still running.\n\nPlease quit it from the system tray first, then run this version again.",
            GuidePro2Wireless = "Hold the top Sync button until the top LEDs flash, then click Connect.",
            GuidePro2Usb = "Connect via a USB-C data cable, then click Connect.",
            GuideJoyCon2Wireless = "Detach L & R, hold inner rail Sync (one by one or together), then Connect.",
            GuideJoyCon2UsbNote = "Joy-Con 2 currently supports wireless only",
            GuidePro1Wireless = "Hold the top Sync button until the bottom LEDs flash, then click Connect.",
            GuidePro1Usb = "Connect via a USB-C data cable, then click Connect."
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
            ModeBle = "无线",
            ModeUsb = "有线 USB",
            WirelessDeviceLabel = "手柄",
            WiredDeviceLabel = "有线手柄",
            NoDeviceRemembered = "自动搜索附近手柄",
            NoUsbDeviceDetected = "未检测到 USB-C 手柄",
            UnpairedTag = "未配对",
            PairingPro1Status = "正在蓝牙配对 Switch Pro…",
            OutputLabel = "输出模式",
            OutputXbox360 = "Xbox 360 (XInput)",
            OutputSwitchPro = "Switch Pro",
            OutputSeparateGroup = "左右独立",
            OutputCombinedGroup = "合体输出",
            OutputEmulatorHint = "（模拟器推荐）",
            FaceLayoutLabel = "ABXY 布局",
            FaceLayoutXbox = "Xbox (B→A)",
            FaceLayoutNintendo = "任天堂 (A→A)",
            AntiCheatAutoPauseLabel = "反作弊游戏自动释放",
            AntiCheatAutoPauseTooltipFmt = "检测到 {0} 启动时自动断开虚拟手柄。",
            Pro1BluetoothHint = "Switch Pro 与电脑蓝牙配对会替换主机配对。要保留主机配对，请用 USB-C 连接。",
            Pro1RePairSelectionRequired = "如需重新配对，请在扫描结果中选择标有 SYNC 的 Switch Pro。",
            Pro1ConflictHintFmt = "检测到 {0} 运行中：建议点「断开」直通原生输入，避免双输入冲突。",
            Pro1BluetoothConflictHintFmt = "检测到 {0} 运行中：建议点「断开」后按手柄任意键唤醒直连原生输入，避免双输入冲突。",
            AntiCheatPausedHintFmt = "检测到 {0}，已自动释放虚拟手柄。",
            SectionBackButtons = "扩展键映射",
            BackButtonsUnmapped = "未设置",
            GripLeftLabel = "左背键",
            GripRightLabel = "右背键",
            CButtonLabel = "C 键",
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
            TargetCapture = "截图键（仅 Switch Pro）",
            SectionTuning = "调校",
            TuningSummaryFmt = "死区 {0:F0}% · 震动 {1:F0}%",
            StickDeadzoneLabel = "摇杆死区",
            RumbleGainLabel = "震动强度",
            JoyCon2OpticalMouseLabel = "光学鼠标",
            JoyCon2MouseActiveTag = "已激活",
            JoyCon2SidewaysModeLabel = "单边横握",
            JoyCon2MouseSpeedLabel = "鼠标速度",
            BtnResetCenter = "重置摇杆居中",
            BtnResetGyro = "重置陀螺仪零偏",
            BtnResetTuningDefaults = "恢复默认",
            ResetCenterTooltip = "放开左右摇杆后点击，仅在内存中重新采集静止原点（不修改手柄固件）。",
            ResetGyroTooltip = "将手柄平放在桌面上，静置约 2 秒以重新校准陀螺仪。",
            SectionSystem = "系统",
            SettingsTitle = "设置",
            BackTooltip = "返回",
            SettingsGroupProtection = "安全与保护",
            SettingsGroupGeneral = "通用",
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
            QuitAppLabel = "退出 Gamepadly",
            ReadyHint = "等待连接 Switch Pro / Joy-Con 2",
            ScanningHint = "正在扫描蓝牙，请长按配对键直到指示灯闪烁",
            ScanningModelFmt = "正在搜索 {0}…",
            ScanModelNotFoundFmt = "未找到 {0}。请长按配对键至指示灯闪烁后重试。",
            ScanningFoundCompanionFmt = "已发现 {0}，继续等待另一只…",
            ScanNotFound = "未发现 Switch Pro 或 Joy-Con 2。请长按配对键至指示灯闪烁后重试（Switch 2 手柄若已在系统蓝牙配对请先删除）。",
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
            UpdateNotifyBody = "点击查看并更新 Gamepadly。",
            AlreadyRunningElevatedNotice = "Gamepadly 已在管理员模式下运行，请从系统托盘打开或先退出后再启动。",
            UpgradeQuitOldNotice = "检测到旧版 Gamepadly 正在运行且未能自动退出。\n\n请先右键系统托盘退出旧版，再重新运行本程序。",
            GuidePro2Wireless = "长按顶部配对键至顶部绿灯闪烁，点击「连接」",
            GuidePro2Usb = "使用 USB-C 数据线连接电脑，直接点击「连接」",
            GuideJoyCon2Wireless = "拆分左右手柄，先后或同时长按内侧配对键，点击「连接」",
            GuideJoyCon2UsbNote = "Joy-Con 2 当前仅支持无线连接",
            GuidePro1Wireless = "长按顶部配对键至底部绿灯闪烁，点击「连接」",
            GuidePro1Usb = "使用 USB-C 数据线连接电脑，直接点击「连接」"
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
            ModeBle = "無線",
            ModeUsb = "有線 USB",
            WirelessDeviceLabel = "控制器",
            WiredDeviceLabel = "有線裝置",
            NoDeviceRemembered = "自動搜尋附近控制器",
            NoUsbDeviceDetected = "未偵測到 USB-C 控制器",
            UnpairedTag = "未配對",
            PairingPro1Status = "正在藍牙配對 Switch Pro…",
            OutputLabel = "輸出模式",
            OutputXbox360 = "Xbox 360 (XInput)",
            OutputSwitchPro = "Switch Pro",
            OutputSeparateGroup = "左右獨立",
            OutputCombinedGroup = "合併輸出",
            OutputEmulatorHint = "（模擬器推薦）",
            FaceLayoutLabel = "ABXY 配置",
            FaceLayoutXbox = "Xbox (B→A)",
            FaceLayoutNintendo = "任天堂 (A→A)",
            AntiCheatAutoPauseLabel = "防作弊遊戲自動釋放",
            AntiCheatAutoPauseTooltipFmt = "偵測到 {0} 啟動時自動斷開虛擬控制器。",
            Pro1BluetoothHint = "Switch Pro 與電腦藍牙配對會取代主機配對。若要保留主機配對，請用 USB-C 連線。",
            Pro1RePairSelectionRequired = "若要重新配對，請在掃描結果中選取標有 SYNC 的 Switch Pro。",
            Pro1ConflictHintFmt = "偵測到 {0} 執行中：建議按「中斷」直通原生輸入，避免雙重輸入。",
            Pro1BluetoothConflictHintFmt = "偵測到 {0} 執行中：建議按「中斷」後按手把任意鍵喚醒直連原生輸入，避免雙重輸入。",
            AntiCheatPausedHintFmt = "偵測到 {0}，已自動釋放虛擬控制器。",
            SectionBackButtons = "擴充鍵對應",
            BackButtonsUnmapped = "未設定",
            GripLeftLabel = "左背鍵",
            GripRightLabel = "右背鍵",
            CButtonLabel = "C 鍵",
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
            TargetCapture = "擷圖鍵（僅限 Switch Pro）",
            SectionTuning = "調校",
            TuningSummaryFmt = "死區 {0:F0}% · 震動 {1:F0}%",
            StickDeadzoneLabel = "搖桿死區",
            RumbleGainLabel = "震動強度",
            JoyCon2OpticalMouseLabel = "光學滑鼠",
            JoyCon2MouseActiveTag = "使用中",
            JoyCon2SidewaysModeLabel = "單邊橫握",
            JoyCon2MouseSpeedLabel = "滑鼠速度",
            BtnResetCenter = "重設搖桿中心",
            BtnResetGyro = "重設陀螺儀零偏",
            BtnResetTuningDefaults = "恢復預設",
            ResetCenterTooltip = "放開左右搖桿後點擊，僅在記憶體中重新採集靜止原點（不寫入手把韌體）。",
            ResetGyroTooltip = "將手把平放在桌面上，靜置約 2 秒以重新校正陀螺儀。",
            SectionSystem = "系統",
            SettingsTitle = "設定",
            BackTooltip = "返回",
            SettingsGroupProtection = "安全與保護",
            SettingsGroupGeneral = "一般",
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
            QuitAppLabel = "結束 Gamepadly",
            ReadyHint = "等待連線 Switch Pro / Joy-Con 2",
            ScanningHint = "正在掃描藍牙，請長按配對鍵直到指示燈閃爍",
            ScanningModelFmt = "正在搜尋 {0}…",
            ScanModelNotFoundFmt = "找不到 {0}。請長按配對鍵，等指示燈閃爍後再試一次。",
            ScanningFoundCompanionFmt = "已發現 {0}，繼續等待另一隻…",
            ScanNotFound = "未偵測到 Switch Pro 或 Joy-Con 2。請長按配對鍵至指示燈閃爍後重試（Switch 2 控制器若已在系統藍牙配對請先移除）。",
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
            UpdateNotifyBody = "點擊查看並更新 Gamepadly。",
            AlreadyRunningElevatedNotice = "Gamepadly 已在系統管理員模式下執行，請從系統匣開啟或先結束後再啟動。",
            UpgradeQuitOldNotice = "偵測到舊版 Gamepadly 仍在執行且無法自動結束。\n\n請先右鍵系統匣結束舊版，再重新執行本程式。",
            GuidePro2Wireless = "長按頂部配對鍵至頂部綠燈閃爍，點擊「連線」",
            GuidePro2Usb = "使用 USB-C 傳輸線連接電腦，直接點擊「連線」",
            GuideJoyCon2Wireless = "拆開左右手把，先後或同時長按內側配對鍵，點擊「連線」",
            GuideJoyCon2UsbNote = "Joy-Con 2 目前僅支援無線連線",
            GuidePro1Wireless = "長按頂部配對鍵至底部綠燈閃爍，點擊「連線」",
            GuidePro1Usb = "使用 USB-C 傳輸線連接電腦，直接點擊「連線」"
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
            ModeBle = "無線",
            ModeUsb = "有線 USB",
            WirelessDeviceLabel = "機器",
            WiredDeviceLabel = "有線機器",
            NoDeviceRemembered = "近くのコントローラーを自動検索",
            NoUsbDeviceDetected = "USB-C コントローラー未検出",
            UnpairedTag = "未ペアリング",
            PairingPro1Status = "Switch Pro を Bluetooth ペアリング中…",
            OutputLabel = "出力モード",
            OutputXbox360 = "Xbox 360 (XInput)",
            OutputSwitchPro = "Switch Pro",
            OutputSeparateGroup = "左右別々",
            OutputCombinedGroup = "左右をまとめる",
            OutputEmulatorHint = "（エミュレーター向け）",
            FaceLayoutLabel = "ABXY 配置",
            FaceLayoutXbox = "Xbox (B→A)",
            FaceLayoutNintendo = "任天堂 (A→A)",
            AntiCheatAutoPauseLabel = "アンチチート起動時に自動解放",
            AntiCheatAutoPauseTooltipFmt = "{0} の起動を検出すると仮想コントローラーを自動切断します。",
            Pro1BluetoothHint = "Switch Pro を PC とペアリングすると、Switch 本体への登録が解除されます。登録を残すには USB-C で接続してください。",
            Pro1RePairSelectionRequired = "再ペアリングするには、検索結果で SYNC と表示された Switch Pro を選択してください。",
            Pro1ConflictHintFmt = "{0} が起動中です。二重入力を防ぐため、ネイティブ対応時は「切断」をおすすめします。",
            Pro1BluetoothConflictHintFmt = "{0} が起動中です。二重入力を防ぐため、「切断」後にいずれかのボタンを押してスリープ解除し、ネイティブ接続してください。",
            AntiCheatPausedHintFmt = "{0} を検出したため仮想コントローラーを安全に解放しました。",
            SectionBackButtons = "追加ボタンの割り当て",
            BackButtonsUnmapped = "オフ",
            GripLeftLabel = "左背面",
            GripRightLabel = "右背面",
            CButtonLabel = "Cボタン",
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
            TargetCapture = "キャプチャー（Switch Pro のみ）",
            SectionTuning = "調整",
            TuningSummaryFmt = "デッドゾーン {0:F0}% · 振動 {1:F0}%",
            StickDeadzoneLabel = "スティックデッドゾーン",
            RumbleGainLabel = "振動の強さ",
            JoyCon2OpticalMouseLabel = "光学マウス",
            JoyCon2MouseActiveTag = "動作中",
            JoyCon2SidewaysModeLabel = "横持ちモード",
            JoyCon2MouseSpeedLabel = "マウス速度",
            BtnResetCenter = "スティック中心をリセット",
            BtnResetGyro = "ジャイロ補正をリセット",
            BtnResetTuningDefaults = "初期値に戻す",
            ResetCenterTooltip = "スティックから指を離して押すと、メモリ上の中心位置を再取得します（本体ファームウェアは書き換えません）。",
            ResetGyroTooltip = "平らな場所に置き、約 2 秒間動かさずにジャイロを再補正します。",
            SectionSystem = "システム",
            SettingsTitle = "設定",
            BackTooltip = "戻る",
            SettingsGroupProtection = "保護",
            SettingsGroupGeneral = "一般",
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
            QuitAppLabel = "Gamepadly を終了",
            ReadyHint = "Switch Pro / Joy-Con 2 の接続待機中",
            ScanningHint = "Bluetooth をスキャン中…ランプが点滅するまでシンクロボタンを長押し",
            ScanningModelFmt = "{0} を検索中…",
            ScanModelNotFoundFmt = "{0} が見つかりません。ランプが点滅するまでシンクロボタンを長押ししてから、もう一度お試しください。",
            ScanningFoundCompanionFmt = "{0} を検出しました。もう一方を待機中…",
            ScanNotFound = "Switch Pro または Joy-Con 2 が見つかりませんでした。シンクロボタンをランプが点滅するまで長押しして再試行してください（Switch 2 コントローラーが Windows の Bluetooth に登録済みの場合は削除してください）。",
            BleNoAdapter = "Bluetooth アダプターが見つかりません。Bluetooth を有効にするか、BLE 対応アダプターまたは USB-C で接続してください。",
            BleUnsupported = "この Bluetooth アダプターは Bluetooth LE (BLE) スキャンに非対応です。対応アダプターまたは USB-C をご利用ください。",
            BleRadioOff = "Windows の Bluetooth がオフです。設定で Bluetooth をオンにしてから再試行してください。",
            BleBlockedByPolicy = "Bluetooth スキャンが Windows のプライバシー設定またはポリシーによりブロックされています。",
            UpdateLabel = "バージョン",
            BtnCheckUpdate = "アップデートを確認",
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
            UpdateNotifyBody = "クリックして Gamepadly を更新します。",
            AlreadyRunningElevatedNotice = "Gamepadly はすでに管理者権限で実行中です。システムトレイから開くか、終了してから再起動してください。",
            UpgradeQuitOldNotice = "古いバージョンの Gamepadly が実行中で自動終了できませんでした。\n\nシステムトレイから終了してから、このバージョンを再実行してください。",
            GuidePro2Wireless = "上部のシンクロボタンを長押しし、上部ランプ点滅後に「接続」",
            GuidePro2Usb = "USB-C データケーブルで PC に接続し、「接続」をクリック",
            GuideJoyCon2Wireless = "左右を分離し、順次または同時に側面シンクロ長押し後に「接続」",
            GuideJoyCon2UsbNote = "Joy-Con 2 は現在無線接続のみ対応しています",
            GuidePro1Wireless = "上部のシンクロボタンを長押しし、下部ランプ点滅後に「接続」",
            GuidePro1Usb = "USB-C データケーブルで PC に接続し、「接続」をクリック"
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
            ModeBle = "무선",
            ModeUsb = "유선 USB",
            WirelessDeviceLabel = "장치",
            WiredDeviceLabel = "유선 장치",
            NoDeviceRemembered = "주변 컨트롤러 자동 검색",
            NoUsbDeviceDetected = "USB-C 컨트롤러 미감지",
            UnpairedTag = "미페어링",
            PairingPro1Status = "Switch Pro 블루투스 페어링 중…",
            OutputLabel = "출력 모드",
            OutputXbox360 = "Xbox 360 (XInput)",
            OutputSwitchPro = "Switch Pro",
            OutputSeparateGroup = "좌우 개별 출력",
            OutputCombinedGroup = "통합 출력",
            OutputEmulatorHint = " (에뮬레이터용)",
            FaceLayoutLabel = "ABXY 배열",
            FaceLayoutXbox = "Xbox (B→A)",
            FaceLayoutNintendo = "닌텐도 (A→A)",
            AntiCheatAutoPauseLabel = "안티치트 실행 시 자동 해제",
            AntiCheatAutoPauseTooltipFmt = "{0} 실행이 감지되면 가상 컨트롤러를 자동으로 해제합니다.",
            Pro1BluetoothHint = "Switch Pro를 PC와 페어링하면 본체와의 페어링이 해제됩니다. 본체와의 페어링을 유지하려면 USB-C로 연결하세요.",
            Pro1RePairSelectionRequired = "다시 페어링하려면 검색 결과에서 SYNC 표시가 있는 Switch Pro를 선택하세요.",
            Pro1ConflictHintFmt = "{0} 실행 중: 이중 입력을 피하려면 네이티브 지원 시 연결 해제를 권장합니다.",
            Pro1BluetoothConflictHintFmt = "{0} 실행 중: 이중 입력을 피하려면 연결 해제 후 아무 버튼이나 눌러 네이티브로 다시 연결하세요.",
            AntiCheatPausedHintFmt = "{0} 감지됨: 가상 컨트롤러를 안전하게 해제했습니다.",
            SectionBackButtons = "추가 버튼 설정",
            BackButtonsUnmapped = "꺼짐",
            GripLeftLabel = "왼쪽 백",
            GripRightLabel = "오른쪽 백",
            CButtonLabel = "C 버튼",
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
            TargetCapture = "캡처 (Switch Pro 전용)",
            SectionTuning = "보정",
            TuningSummaryFmt = "데드존 {0:F0}% · 진동 {1:F0}%",
            StickDeadzoneLabel = "스틱 데드존",
            RumbleGainLabel = "진동 세기",
            JoyCon2OpticalMouseLabel = "광학 마우스",
            JoyCon2MouseActiveTag = "활성",
            JoyCon2SidewaysModeLabel = "가로 잡기 모드",
            JoyCon2MouseSpeedLabel = "마우스 속도",
            BtnResetCenter = "스틱 중심 재설정",
            BtnResetGyro = "자이로 영점 재설정",
            BtnResetTuningDefaults = "기본값 복원",
            ResetCenterTooltip = "양쪽 스틱에서 손을 뗀 뒤 누르면 메모리상의 정지 중심을 다시 측정합니다(펌웨어는 수정하지 않음).",
            ResetGyroTooltip = "컨트롤러를 평평한 곳에 약 2초간 가만히 두면 자이로가 다시 보정됩니다.",
            SectionSystem = "시스템",
            SettingsTitle = "설정",
            BackTooltip = "뒤로",
            SettingsGroupProtection = "보호",
            SettingsGroupGeneral = "일반",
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
            QuitAppLabel = "Gamepadly 종료",
            ReadyHint = "Switch Pro / Joy-Con 2 연결 대기 중",
            ScanningHint = "Bluetooth 스캔 중... LED가 깜박일 때까지 싱크 버튼을 길게 누르세요",
            ScanningModelFmt = "{0} 검색 중…",
            ScanModelNotFoundFmt = "{0} 컨트롤러를 찾을 수 없습니다. 표시등이 깜박일 때까지 싱크 버튼을 길게 누른 후 다시 시도하세요.",
            ScanningFoundCompanionFmt = "{0} 발견, 다른 한쪽 대기 중...",
            ScanNotFound = "Switch Pro 또는 Joy-Con 2가 감지되지 않았습니다. 싱크 버튼을 LED가 깜박일 때까지 길게 누른 뒤 다시 시도하세요 (Switch 2 컨트롤러가 Windows 블루투스에 페어링되어 있다면 먼저 제거하세요).",
            BleNoAdapter = "블루투스 어댑터가 감지되지 않았습니다. 블루투스를 켜거나 BLE 어댑터 또는 USB-C를 사용하세요.",
            BleUnsupported = "현재 블루투스 어댑터는 Bluetooth LE(BLE) 스캔을 지원하지 않습니다. BLE 어댑터나 USB-C를 사용하세요.",
            BleRadioOff = "Windows 블루투스가 꺼져 있습니다. 설정에서 블루투스를 켠 뒤 다시 시도하세요.",
            BleBlockedByPolicy = "Windows 개인 정보 설정 또는 시스템 정책으로 블루투스 스캔이 차단되었습니다.",
            UpdateLabel = "버전",
            BtnCheckUpdate = "업데이트 확인",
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
            UpdateNotifyBody = "클릭하여 Gamepadly를 업데이트하세요.",
            AlreadyRunningElevatedNotice = "Gamepadly가 이미 관리자 권한으로 실행 중입니다. 시스템 트레이에서 열거나 먼저 종료한 뒤 다시 실행하세요.",
            UpgradeQuitOldNotice = "이전 버전의 Gamepadly가 실행 중이며 자동으로 종료되지 않았습니다.\n\n시스템 트레이에서 먼저 종료한 뒤 이 버전을 다시 실행하세요.",
            GuidePro2Wireless = "상단 싱크 버튼을 길게 눌러 상단 LED가 깜박이면 연결을 누르세요",
            GuidePro2Usb = "USB-C 데이터 케이블로 PC에 연결한 뒤 연결을 누르세요",
            GuideJoyCon2Wireless = "좌우를 분리해 차례로 또는 동시에 내측 싱크를 길게 누른 뒤 연결",
            GuideJoyCon2UsbNote = "Joy-Con 2는 현재 무선 연결만 지원합니다",
            GuidePro1Wireless = "상단 싱크 버튼을 길게 눌러 하단 LED가 깜박이면 연결을 누르세요",
            GuidePro1Usb = "USB-C 데이터 케이블로 PC에 연결한 뒤 연결을 누르세요"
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
            ModeBle = "Sin cable",
            ModeUsb = "Cable USB",
            WirelessDeviceLabel = "Mando",
            WiredDeviceLabel = "Por cable",
            NoDeviceRemembered = "Detectar automáticamente",
            NoUsbDeviceDetected = "No se detecta mando USB-C",
            UnpairedTag = "Sin vincular",
            PairingPro1Status = "Emparejando Switch Pro (Bluetooth)...",
            OutputLabel = "Modo salida",
            OutputXbox360 = "Xbox 360 (XInput)",
            OutputSwitchPro = "Switch Pro",
            OutputSeparateGroup = "Por separado",
            OutputCombinedGroup = "En un solo mando",
            OutputEmulatorHint = " (para emuladores)",
            FaceLayoutLabel = "Botones ABXY",
            FaceLayoutXbox = "Xbox (B→A)",
            FaceLayoutNintendo = "Nintendo (A→A)",
            AntiCheatAutoPauseLabel = "Liberar al abrir antitrampas",
            AntiCheatAutoPauseTooltipFmt = "Desconecta automáticamente el mando virtual al iniciar {0}.",
            Pro1BluetoothHint = "Al emparejar el Switch Pro con el PC, se pierde el emparejamiento con la consola. Usa USB-C para conservarlo.",
            Pro1RePairSelectionRequired = "Para volver a emparejarlo, selecciona el Switch Pro marcado con SYNC en los resultados de la búsqueda.",
            Pro1ConflictHintFmt = "{0} activo: desconecta para usar entrada nativa Switch Pro y evitar entrada doble.",
            Pro1BluetoothConflictHintFmt = "{0} activo: desconecta y pulsa cualquier botón para despertar Switch Pro en modo nativo sin entrada doble.",
            AntiCheatPausedHintFmt = "Pausado por {0}: mando virtual liberado con seguridad.",
            SectionBackButtons = "Botones extra",
            BackButtonsUnmapped = "Desactivado",
            GripLeftLabel = "Trasero izq.",
            GripRightLabel = "Trasero der.",
            CButtonLabel = "Botón C",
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
            TargetCapture = "Captura (solo Switch Pro)",
            SectionTuning = "Ajustes",
            TuningSummaryFmt = "Zona muerta {0:F0}% · Vibración {1:F0}%",
            StickDeadzoneLabel = "Zona muerta",
            RumbleGainLabel = "Vibración",
            JoyCon2OpticalMouseLabel = "Ratón óptico",
            JoyCon2MouseActiveTag = "Activo",
            JoyCon2SidewaysModeLabel = "Modo horizontal",
            JoyCon2MouseSpeedLabel = "Velocidad ratón",
            BtnResetCenter = "Centrar sticks",
            BtnResetGyro = "Calibrar giroscopio",
            BtnResetTuningDefaults = "Restablecer valores",
            ResetCenterTooltip = "Suelta ambos sticks y pulsa para recapturar el centro en memoria (no modifica el firmware).",
            ResetGyroTooltip = "Deja el mando sobre una superficie plana sin moverlo durante unos 2 s para recalibrar el giroscopio.",
            SectionSystem = "Sistema",
            SettingsTitle = "Ajustes",
            BackTooltip = "Atrás",
            SettingsGroupProtection = "Protección",
            SettingsGroupGeneral = "General",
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
            TrayOpen = "Abrir Gamepadly",
            OnlineTestLabel = "Probar mando online",
            TrayCheckUpdate = "Buscar actualizaciones",
            TrayUpdateAvailableFmt = "Actualizar a v{0}...",
            TrayQuit = "Salir",
            QuitAppLabel = "Salir de Gamepadly",
            ReadyHint = "Listo para Switch Pro / Joy-Con 2",
            ScanningHint = "Buscando Bluetooth... Mantén pulsado Sync hasta que parpadeen los LED",
            ScanningModelFmt = "Buscando {0}…",
            ScanModelNotFoundFmt = "No se encontró {0}. Mantén pulsado el botón Sync hasta que parpadeen los LED y vuelve a intentarlo.",
            ScanningFoundCompanionFmt = "{0} detectado, esperando el otro lado...",
            ScanNotFound = "No se encontró Switch Pro ni Joy-Con 2. Mantén pulsado el botón Sync hasta que parpadeen los LED e inténtalo de nuevo (elimina los mandos Switch 2 del Bluetooth de Windows si ya estaban emparejados).",
            BleNoAdapter = "No se detectó ningún adaptador Bluetooth. Activa el Bluetooth, conecta un adaptador BLE o usa USB-C.",
            BleUnsupported = "Este adaptador Bluetooth no admite escaneo Bluetooth LE (BLE). Usa un adaptador BLE o conéctalo por USB-C.",
            BleRadioOff = "El Bluetooth de Windows está desactivado. Actívalo en Configuración de Windows e inténtalo de nuevo.",
            BleBlockedByPolicy = "El escaneo Bluetooth está bloqueado por la privacidad o directiva de Windows.",
            UpdateLabel = "Versión",
            BtnCheckUpdate = "Buscar actualizaciones",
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
            UpdateNotifyTitleFmt = "Gamepadly v{0} disponible",
            UpdateNotifyBody = "Haz clic para revisar e instalar la actualización.",
            AlreadyRunningElevatedNotice = "Gamepadly ya se está ejecutando como administrador. Ábrelo o ciérralo desde la bandeja del sistema primero.",
            UpgradeQuitOldNotice = "Una versión anterior de Gamepadly sigue en ejecución.\n\nCiérrala primero desde la bandeja del sistema y vuelve a abrir esta versión.",
            GuidePro2Wireless = "Mantén Sync superior hasta que parpadeen los LED y pulsa Conectar.",
            GuidePro2Usb = "Conecta con un cable de datos USB-C y pulsa Conectar.",
            GuideJoyCon2Wireless = "Separa L y R, mantén Sync en cada riel (juntos o por turno) y Conectar.",
            GuideJoyCon2UsbNote = "Joy-Con 2 solo admite conexión inalámbrica",
            GuidePro1Wireless = "Mantén Sync superior hasta que parpadeen los LED inferiores y pulsa Conectar.",
            GuidePro1Usb = "Conecta con un cable de datos USB-C y pulsa Conectar."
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
            ModeBle = "Sem fio",
            ModeUsb = "Cabo USB",
            WirelessDeviceLabel = "Controle",
            WiredDeviceLabel = "Com fio",
            NoDeviceRemembered = "Descobrir automaticamente",
            NoUsbDeviceDetected = "Nenhum controle USB-C detectado",
            UnpairedTag = "Não pareado",
            PairingPro1Status = "Pareando Switch Pro (Bluetooth)...",
            OutputLabel = "Modo de saída",
            OutputXbox360 = "Xbox 360 (XInput)",
            OutputSwitchPro = "Switch Pro",
            OutputSeparateGroup = "Controles separados",
            OutputCombinedGroup = "Controle único",
            OutputEmulatorHint = " (para emuladores)",
            FaceLayoutLabel = "Layout ABXY",
            FaceLayoutXbox = "Xbox (B→A)",
            FaceLayoutNintendo = "Nintendo (A→A)",
            AntiCheatAutoPauseLabel = "Liberar ao abrir anti-cheat",
            AntiCheatAutoPauseTooltipFmt = "Desconecta automaticamente o controle virtual ao abrir {0}.",
            Pro1BluetoothHint = "Parear o Switch Pro com o PC desfaz o pareamento com o console. Use USB-C para mantê-lo.",
            Pro1RePairSelectionRequired = "Para parear novamente, selecione o Switch Pro marcado com SYNC nos resultados da busca.",
            Pro1ConflictHintFmt = "{0} em execução: desconecte para entrada nativa Switch Pro e evitar entrada dupla.",
            Pro1BluetoothConflictHintFmt = "{0} em execução: desconecte e aperte qualquer botão para acordar o Switch Pro nativamente sem entrada dupla.",
            AntiCheatPausedHintFmt = "Pausado para {0}: controle virtual liberado com segurança.",
            SectionBackButtons = "Botões extras",
            BackButtonsUnmapped = "Desativado",
            GripLeftLabel = "Traseiro esq.",
            GripRightLabel = "Traseiro dir.",
            CButtonLabel = "Botão C",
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
            TargetCapture = "Captura (só no Switch Pro)",
            SectionTuning = "Ajustes",
            TuningSummaryFmt = "Zona morta {0:F0}% · Vibração {1:F0}%",
            StickDeadzoneLabel = "Zona morta",
            RumbleGainLabel = "Vibração",
            JoyCon2OpticalMouseLabel = "Mouse óptico",
            JoyCon2MouseActiveTag = "Ativo",
            JoyCon2SidewaysModeLabel = "Modo horizontal",
            JoyCon2MouseSpeedLabel = "Velocidade mouse",
            BtnResetCenter = "Centralizar sticks",
            BtnResetGyro = "Zerar giroscópio",
            BtnResetTuningDefaults = "Restaurar padrões",
            ResetCenterTooltip = "Solte os analógicos e clique para recapturar o centro em memória (não altera o firmware).",
            ResetGyroTooltip = "Deixe o controle parado em uma superfície plana por cerca de 2 s para recalibrar o giroscópio.",
            SectionSystem = "Sistema",
            SettingsTitle = "Configurações",
            BackTooltip = "Voltar",
            SettingsGroupProtection = "Proteção",
            SettingsGroupGeneral = "Geral",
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
            TrayOpen = "Abrir Gamepadly",
            OnlineTestLabel = "Testar controle online",
            TrayCheckUpdate = "Verificar atualizações",
            TrayUpdateAvailableFmt = "Atualizar para v{0}...",
            TrayQuit = "Sair",
            QuitAppLabel = "Sair do Gamepadly",
            ReadyHint = "Pronto para Switch Pro / Joy-Con 2",
            ScanningHint = "Buscando Bluetooth... Segure Sync até os LEDs piscarem",
            ScanningModelFmt = "Procurando {0}…",
            ScanModelNotFoundFmt = "Não foi possível encontrar {0}. Segure o botão Sync até os LEDs piscarem e tente de novo.",
            ScanningFoundCompanionFmt = "{0} encontrado, aguardando o outro lado...",
            ScanNotFound = "Nenhum Switch Pro ou Joy-Con 2 encontrado. Segure o botão Sync até os LEDs piscarem e tente novamente (remova controles Switch 2 do Bluetooth do Windows se já estiverem pareados).",
            BleNoAdapter = "Nenhum adaptador Bluetooth detectado. Ative o Bluetooth, conecte um adaptador BLE ou use USB-C.",
            BleUnsupported = "Este adaptador Bluetooth não oferece suporte a Bluetooth LE (BLE). Use um adaptador BLE ou conecte via USB-C.",
            BleRadioOff = "O Bluetooth do Windows está desativado. Ative o Bluetooth nas Configurações do Windows e tente novamente.",
            BleBlockedByPolicy = "A busca Bluetooth está bloqueada pelas configurações de privacidade ou política do Windows.",
            UpdateLabel = "Versão",
            BtnCheckUpdate = "Verificar atualizações",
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
            UpdateNotifyTitleFmt = "Gamepadly v{0} disponível",
            UpdateNotifyBody = "Clique para revisar e instalar a atualização.",
            AlreadyRunningElevatedNotice = "O Gamepadly já está em execução como administrador. Abra ou encerre pela bandeja do sistema primeiro.",
            UpgradeQuitOldNotice = "Uma instância anterior do Gamepadly ainda está em execução.\n\nEncerre-a primeiro pela bandeja do sistema e execute esta versão novamente.",
            GuidePro2Wireless = "Segure Sync superior até os LEDs piscarem e clique em Conectar.",
            GuidePro2Usb = "Conecte com um cabo de dados USB-C e clique em Conectar.",
            GuideJoyCon2Wireless = "Separe L e R, segure Sync no trilho (juntos ou um por vez) e Conectar.",
            GuideJoyCon2UsbNote = "Joy-Con 2 suporta apenas conexão sem fio",
            GuidePro1Wireless = "Segure Sync superior até os LEDs inferiores piscarem e clique em Conectar.",
            GuidePro1Usb = "Conecte com um cabo de dados USB-C e clique em Conectar."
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
            ModeBle = "Kabellos",
            ModeUsb = "USB-Kabel",
            WirelessDeviceLabel = "Controller",
            WiredDeviceLabel = "Kabel",
            NoDeviceRemembered = "Automatisch suchen",
            NoUsbDeviceDetected = "Kein USB-C-Controller erkannt",
            UnpairedTag = "Ungekoppelt",
            PairingPro1Status = "Kopple Switch Pro (Bluetooth)...",
            OutputLabel = "Ausgabemodus",
            OutputXbox360 = "Xbox 360 (XInput)",
            OutputSwitchPro = "Switch Pro",
            OutputSeparateGroup = "Getrennte Controller",
            OutputCombinedGroup = "Ein Controller",
            OutputEmulatorHint = " (für Emulatoren)",
            FaceLayoutLabel = "ABXY-Layout",
            FaceLayoutXbox = "Xbox (B→A)",
            FaceLayoutNintendo = "Nintendo (A→A)",
            AntiCheatAutoPauseLabel = "Bei Anti-Cheat freigeben",
            AntiCheatAutoPauseTooltipFmt = "Trennt den virtuellen Controller automatisch beim Start von {0}.",
            Pro1BluetoothHint = "Beim Koppeln des Switch Pro mit dem PC geht die Kopplung mit der Konsole verloren. Über USB-C bleibt sie erhalten.",
            Pro1RePairSelectionRequired = "Wähle zum erneuten Koppeln den mit SYNC gekennzeichneten Switch Pro in den Suchergebnissen aus.",
            Pro1ConflictHintFmt = "{0} läuft: Zum Vermeiden doppelter Eingaben bei nativer Unterstützung trennen.",
            Pro1BluetoothConflictHintFmt = "{0} läuft: Trennen und eine beliebige Taste drücken, um Switch Pro nativ aufzuwecken (keine Doppeleingabe).",
            AntiCheatPausedHintFmt = "Für {0} pausiert: Virtueller Controller sicher getrennt.",
            SectionBackButtons = "Zusatztasten",
            BackButtonsUnmapped = "Aus",
            GripLeftLabel = "Hinten links",
            GripRightLabel = "Hinten rechts",
            CButtonLabel = "C-Taste",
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
            TargetCapture = "Aufnahme (nur Switch Pro)",
            SectionTuning = "Feinabstimmung",
            TuningSummaryFmt = "Totzone {0:F0}% · Vibration {1:F0}%",
            StickDeadzoneLabel = "Totzone",
            RumbleGainLabel = "Vibration",
            JoyCon2OpticalMouseLabel = "Optische Maus",
            JoyCon2MouseActiveTag = "Aktiv",
            JoyCon2SidewaysModeLabel = "Querformat-Modus",
            JoyCon2MouseSpeedLabel = "Maustempo",
            BtnResetCenter = "Sticks zentrieren",
            BtnResetGyro = "Gyro kalibrieren",
            BtnResetTuningDefaults = "Standardwerte",
            ResetCenterTooltip = "Beide Sticks loslassen und klicken, um die Ruhemitte im Arbeitsspeicher neu zu erfassen (keine Firmware-Änderung).",
            ResetGyroTooltip = "Den Controller etwa 2 Sekunden flach und ruhig liegen lassen, um das Gyroskop neu zu kalibrieren.",
            SectionSystem = "System",
            SettingsTitle = "Einstellungen",
            BackTooltip = "Zurück",
            SettingsGroupProtection = "Schutz",
            SettingsGroupGeneral = "Allgemein",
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
            TrayOpen = "Gamepadly öffnen",
            OnlineTestLabel = "Online-Controller-Test",
            TrayCheckUpdate = "Nach Updates suchen",
            TrayUpdateAvailableFmt = "Auf v{0} aktualisieren...",
            TrayQuit = "Beenden",
            QuitAppLabel = "Gamepadly beenden",
            ReadyHint = "Bereit für Switch Pro / Joy-Con 2",
            ScanningHint = "Suche Bluetooth... Sync-Taste gedrückt halten, bis die LEDs blinken",
            ScanningModelFmt = "Suche nach {0}…",
            ScanModelNotFoundFmt = "{0} nicht gefunden. Halte die Sync-Taste gedrückt, bis die LEDs blinken, und versuche es erneut.",
            ScanningFoundCompanionFmt = "{0} gefunden, warte auf die andere Seite...",
            ScanNotFound = "Kein Switch Pro oder Joy-Con 2 gefunden. Sync-Taste gedrückt halten, bis die LEDs blinken, und erneut versuchen (Switch-2-Controller bei bestehender Kopplung zuerst aus Windows-Bluetooth entfernen).",
            BleNoAdapter = "Kein Bluetooth-Adapter erkannt. Bluetooth aktivieren, einen BLE-Adapter anschließen oder USB-C verwenden.",
            BleUnsupported = "Dieser Bluetooth-Adapter unterstützt kein Bluetooth LE (BLE). Bitte einen BLE-Adapter oder USB-C verwenden.",
            BleRadioOff = "Windows-Bluetooth ist deaktiviert. Bluetooth in den Windows-Einstellungen einschalten und erneut versuchen.",
            BleBlockedByPolicy = "Bluetooth-Suche wird durch Windows-Datenschutz oder Systemrichtlinien blockiert.",
            UpdateLabel = "Version",
            BtnCheckUpdate = "Nach Updates suchen",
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
            UpdateNotifyTitleFmt = "Gamepadly v{0} verfügbar",
            UpdateNotifyBody = "Klicken, um das Update zu prüfen und zu installieren.",
            AlreadyRunningElevatedNotice = "Gamepadly läuft bereits mit Administratorrechten. Bitte zuerst über das Infobereich-Symbol öffnen oder beenden.",
            UpgradeQuitOldNotice = "Eine ältere Instanz von Gamepadly läuft noch.\n\nBitte zuerst im Infobereich beenden und diese Version erneut starten.",
            GuidePro2Wireless = "Obere Sync-Taste halten, bis die oberen LEDs blinken, dann Verbinden.",
            GuidePro2Usb = "Per USB-C-Datenkabel mit dem PC verbinden, dann Verbinden.",
            GuideJoyCon2Wireless = "L & R trennen, Sync an beiden Schienen (nacheinander oder gleichzeitig) halten.",
            GuideJoyCon2UsbNote = "Joy-Con 2 unterstützt derzeit nur kabellose Verbindung",
            GuidePro1Wireless = "Obere Sync-Taste halten, bis die unteren LEDs blinken, dann Verbinden.",
            GuidePro1Usb = "Per USB-C-Datenkabel mit dem PC verbinden, dann Verbinden."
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
            ModeBle = "Sans fil",
            ModeUsb = "USB filaire",
            WirelessDeviceLabel = "Manette",
            WiredDeviceLabel = "Filaire",
            NoDeviceRemembered = "Détection automatique",
            NoUsbDeviceDetected = "Aucune manette USB-C détectée",
            UnpairedTag = "Non appairé",
            PairingPro1Status = "Appairage de Switch Pro (Bluetooth)...",
            OutputLabel = "Mode sortie",
            OutputXbox360 = "Xbox 360 (XInput)",
            OutputSwitchPro = "Switch Pro",
            OutputSeparateGroup = "Manettes séparées",
            OutputCombinedGroup = "Une seule manette",
            OutputEmulatorHint = " (pour les émulateurs)",
            FaceLayoutLabel = "Touches ABXY",
            FaceLayoutXbox = "Xbox (B→A)",
            FaceLayoutNintendo = "Nintendo (A→A)",
            AntiCheatAutoPauseLabel = "Libérer pour anti-triche",
            AntiCheatAutoPauseTooltipFmt = "Déconnecte automatiquement la manette virtuelle au lancement de {0}.",
            Pro1BluetoothHint = "Appairer la manette Switch Pro au PC remplace l'appairage avec la console. Utilisez un câble USB-C pour le conserver.",
            Pro1RePairSelectionRequired = "Pour refaire l'appairage, sélectionnez la manette Switch Pro marquée SYNC dans les résultats de recherche.",
            Pro1ConflictHintFmt = "{0} détecté : déconnectez pour l'entrée native Switch Pro et éviter les doubles saisies.",
            Pro1BluetoothConflictHintFmt = "{0} détecté : déconnectez puis appuyez sur un bouton pour réveiller Switch Pro en natif sans double saisie.",
            AntiCheatPausedHintFmt = "En pause pour {0} : manette virtuelle libérée.",
            SectionBackButtons = "Boutons supplémentaires",
            BackButtonsUnmapped = "Désactivé",
            GripLeftLabel = "Arrière gauche",
            GripRightLabel = "Arrière droit",
            CButtonLabel = "Bouton C",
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
            TargetCapture = "Capture (Switch Pro uniquement)",
            SectionTuning = "Réglages",
            TuningSummaryFmt = "Zone morte {0:F0}% · Vibration {1:F0}%",
            StickDeadzoneLabel = "Zone morte",
            RumbleGainLabel = "Vibration",
            JoyCon2OpticalMouseLabel = "Souris optique",
            JoyCon2MouseActiveTag = "Actif",
            JoyCon2SidewaysModeLabel = "Mode horizontal",
            JoyCon2MouseSpeedLabel = "Vitesse souris",
            BtnResetCenter = "Centrer les sticks",
            BtnResetGyro = "Calibrer le gyro",
            BtnResetTuningDefaults = "Réinitialiser",
            ResetCenterTooltip = "Relâchez les sticks puis cliquez pour recapturer le centre en mémoire (sans modifier le firmware).",
            ResetGyroTooltip = "Posez la manette à plat sans la bouger pendant environ 2 s pour recalibrer le gyroscope.",
            SectionSystem = "Système",
            SettingsTitle = "Paramètres",
            BackTooltip = "Retour",
            SettingsGroupProtection = "Protection",
            SettingsGroupGeneral = "Général",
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
            TrayOpen = "Ouvrir Gamepadly",
            OnlineTestLabel = "Tester la manette en ligne",
            TrayCheckUpdate = "Vérifier les mises à jour",
            TrayUpdateAvailableFmt = "Mettre à jour vers v{0}...",
            TrayQuit = "Quitter",
            QuitAppLabel = "Quitter Gamepadly",
            ReadyHint = "Prêt pour Switch Pro / Joy-Con 2",
            ScanningHint = "Recherche Bluetooth... Maintenez Sync jusqu'au clignotement des voyants",
            ScanningModelFmt = "Recherche de {0}…",
            ScanModelNotFoundFmt = "{0} introuvable. Maintenez le bouton Sync enfoncé jusqu’à ce que les voyants clignotent, puis réessayez.",
            ScanningFoundCompanionFmt = "{0} détecté, attente de l'autre côté...",
            ScanNotFound = "Aucun Switch Pro ou Joy-Con 2 détecté. Maintenez le bouton Sync jusqu'au clignotement des voyants puis réessayez (supprimez les manettes Switch 2 du Bluetooth Windows si déjà appairées).",
            BleNoAdapter = "Aucun adaptateur Bluetooth détecté. Activez le Bluetooth, branchez un adaptateur BLE ou utilisez USB-C.",
            BleUnsupported = "Cet adaptateur Bluetooth ne prend pas en charge le Bluetooth LE (BLE). Utilisez un adaptateur BLE ou USB-C.",
            BleRadioOff = "Le Bluetooth Windows est désactivé. Activez-le dans les paramètres Windows puis réessayez.",
            BleBlockedByPolicy = "L'analyse Bluetooth est bloquée par les paramètres de confidentialité ou la stratégie Windows.",
            UpdateLabel = "Version",
            BtnCheckUpdate = "Vérifier les mises à jour",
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
            UpdateNotifyTitleFmt = "Gamepadly v{0} disponible",
            UpdateNotifyBody = "Cliquez pour vérifier et installer la mise à jour.",
            AlreadyRunningElevatedNotice = "Gamepadly s'exécute déjà en mode administrateur. Ouvrez-le ou quittez-le d'abord depuis la zone de notification.",
            UpgradeQuitOldNotice = "Une ancienne instance de Gamepadly est toujours active.\n\nVeuillez d'abord la quitter depuis la zone de notification, puis relancer cette version.",
            GuidePro2Wireless = "Maintenez Sync en haut jusqu'au clignotement des voyants, puis Connecter.",
            GuidePro2Usb = "Branchez un câble de données USB-C puis cliquez sur Connecter.",
            GuideJoyCon2Wireless = "Séparez L et R, maintenez Sync sur chaque rail (ensemble ou tour à tour).",
            GuideJoyCon2UsbNote = "Joy-Con 2 prend uniquement en charge le sans-fil",
            GuidePro1Wireless = "Maintenez Sync en haut jusqu'au clignotement des voyants en bas, puis Connecter.",
            GuidePro1Usb = "Branchez un câble de données USB-C puis cliquez sur Connecter."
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
            ModeBle = "Беспровод.",
            ModeUsb = "Кабель USB",
            WirelessDeviceLabel = "Геймпад",
            WiredDeviceLabel = "Кабель",
            NoDeviceRemembered = "Автопоиск поблизости",
            NoUsbDeviceDetected = "Геймпад USB-C не обнаружен",
            UnpairedTag = "Не сопряж.",
            PairingPro1Status = "Сопряжение Switch Pro (Bluetooth)…",
            OutputLabel = "Режим выхода",
            OutputXbox360 = "Xbox 360 (XInput)",
            OutputSwitchPro = "Switch Pro",
            OutputSeparateGroup = "Два геймпада",
            OutputCombinedGroup = "Один геймпад",
            OutputEmulatorHint = " (для эмуляторов)",
            FaceLayoutLabel = "Кнопки ABXY",
            FaceLayoutXbox = "Xbox (B→A)",
            FaceLayoutNintendo = "Nintendo (A→A)",
            AntiCheatAutoPauseLabel = "Освобождать для античита",
            AntiCheatAutoPauseTooltipFmt = "Автоматически отключает виртуальный геймпад при запуске {0}.",
            Pro1BluetoothHint = "При сопряжении Switch Pro с ПК сопряжение с консолью сбрасывается. Чтобы сохранить его, подключитесь по USB-C.",
            Pro1RePairSelectionRequired = "Для повторного сопряжения выберите в результатах поиска Switch Pro с пометкой SYNC.",
            Pro1ConflictHintFmt = "Запущен {0}: отключите мост для нативного Switch Pro без двойного ввода.",
            Pro1BluetoothConflictHintFmt = "Запущен {0}: отключите мост и нажмите любую кнопку для пробуждения Switch Pro в нативном режиме без двойного ввода.",
            AntiCheatPausedHintFmt = "Пауза для {0}: виртуальный геймпад безопасно отключён.",
            SectionBackButtons = "Дополнительные кнопки",
            BackButtonsUnmapped = "Выкл.",
            GripLeftLabel = "Левая задняя",
            GripRightLabel = "Правая задняя",
            CButtonLabel = "Кнопка C",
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
            TargetCapture = "Снимок (только Switch Pro)",
            SectionTuning = "Настройка",
            TuningSummaryFmt = "Мёртвая зона {0:F0}% · Вибрация {1:F0}%",
            StickDeadzoneLabel = "Мёртвая зона",
            RumbleGainLabel = "Вибрация",
            JoyCon2OpticalMouseLabel = "Оптическая мышь",
            JoyCon2MouseActiveTag = "Активна",
            JoyCon2SidewaysModeLabel = "Горизонтальный режим",
            JoyCon2MouseSpeedLabel = "Скорость мыши",
            BtnResetCenter = "Центр стиков",
            BtnResetGyro = "Калибровка гиро",
            BtnResetTuningDefaults = "Сбросить по умолчанию",
            ResetCenterTooltip = "Отпустите стики и нажмите, чтобы заново определить центр в памяти (прошивка не изменяется).",
            ResetGyroTooltip = "Положите геймпад на ровную поверхность и не двигайте его около 2 секунд для повторной калибровки гироскопа.",
            SectionSystem = "Система",
            SettingsTitle = "Настройки",
            BackTooltip = "Назад",
            SettingsGroupProtection = "Защита",
            SettingsGroupGeneral = "Общие",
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
            TrayOpen = "Открыть Gamepadly",
            OnlineTestLabel = "Онлайн-тест геймпада",
            TrayCheckUpdate = "Проверить обновления",
            TrayUpdateAvailableFmt = "Обновить до v{0}…",
            TrayQuit = "Выход",
            QuitAppLabel = "Выйти из Gamepadly",
            ReadyHint = "Ожидание Switch Pro / Joy-Con 2",
            ScanningHint = "Поиск Bluetooth… удерживайте кнопку Sync до мигания индикаторов",
            ScanningModelFmt = "Поиск {0}…",
            ScanModelNotFoundFmt = "Не удалось найти {0}. Удерживайте кнопку Sync, пока индикаторы не начнут мигать, и повторите попытку.",
            ScanningFoundCompanionFmt = "Найден {0}, ожидание второго контроллера…",
            ScanNotFound = "Switch Pro или Joy-Con 2 не найдены. Удерживайте кнопку Sync до мигания индикаторов и повторите попытку (удалите контроллеры Switch 2 из Bluetooth Windows, если они уже были сопряжены).",
            BleNoAdapter = "Адаптер Bluetooth не найден. Включите Bluetooth, подключите адаптер BLE или используйте USB-C.",
            BleUnsupported = "Этот адаптер Bluetooth не поддерживает Bluetooth LE (BLE). Используйте адаптер BLE или подключение по USB-C.",
            BleRadioOff = "Bluetooth в Windows отключён. Включите Bluetooth в параметрах Windows и повторите попытку.",
            BleBlockedByPolicy = "Поиск Bluetooth заблокирован настройками конфиденциальности или политикой Windows.",
            UpdateLabel = "Версия",
            BtnCheckUpdate = "Проверить обновления",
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
            UpdateNotifyBody = "Нажмите, чтобы установить обновление Gamepadly.",
            AlreadyRunningElevatedNotice = "Gamepadly уже запущен от имени администратора. Сначала откройте или закройте его через значок в трее.",
            UpgradeQuitOldNotice = "Предыдущая версия Gamepadly всё ещё работает.\n\nЗакройте её через значок в трее, затем запустите эту версию снова.",
            GuidePro2Wireless = "Удерживайте верхнюю кнопку Sync до мигания индикаторов, затем «Подключить».",
            GuidePro2Usb = "Подключите кабель данных USB-C к ПК и нажмите «Подключить».",
            GuideJoyCon2Wireless = "Разделите L и R, зажмите Sync на рельсах (вместе или по очереди) и «Подключить».",
            GuideJoyCon2UsbNote = "Joy-Con 2 сейчас поддерживает только беспроводное подключение",
            GuidePro1Wireless = "Удерживайте верхнюю кнопку Sync до мигания нижних индикаторов, затем «Подключить».",
            GuidePro1Usb = "Подключите кабель данных USB-C к ПК и нажмите «Подключить»."
        }
    };
}
