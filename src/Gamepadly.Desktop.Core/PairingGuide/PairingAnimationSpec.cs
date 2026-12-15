namespace Gamepadly.Desktop.Core.PairingGuide;

/// <summary>
/// Supported controller hardware models shown in the interactive pairing guide.
/// </summary>
public enum PairingControllerModel
{
    Switch2Pro = 0,
    JoyCon2 = 1,
    Switch1Pro = 2
}

/// <summary>
/// Active demonstration mode for the pairing guide stage.
/// </summary>
public enum PairingDemoMode
{
    Wireless = 0,
    WiredUsb = 1
}

/// <summary>
/// Visual actor rendered inside the magnified action loupe.
/// </summary>
public enum PairingActorKind
{
    Finger = 0,
    UsbCCable = 1
}

/// <summary>
/// LED chase/illumination cadence for the 4 player indicator lights.
/// </summary>
public enum LedChasePattern
{
    /// <summary>Classic Switch pairing sweep: 1 -> 2 -> 3 -> 4 -> 3 -> 2 -> 1.</summary>
    BackAndForth = 0,

    /// <summary>One-way left-to-right sweep: 1 -> 2 -> 3 -> 4.</summary>
    LeftToRight = 1,

    /// <summary>Steady Player 1 indicator (wired USB-C connected state).</summary>
    SolidFirst = 2
}

public readonly record struct StagePoint(double X, double Y);

public readonly record struct RgbColor(byte R, byte G, byte B);

/// <summary>
/// Declarative, easily editable animation blueprint for a controller pairing demonstration.
/// All three controllers share one unified 344x130 two-zone layout:
/// - Left zone (x: 12..148): full hardware silhouette context with live focus point and synced LEDs.
/// - Right zone (x: 170..332): magnified hardware edge/rail loupe with animated finger or USB-C plug.
/// Edit timing, coordinates, LED colors, or add new hardware directly in <see cref="PairingAnimationCatalog"/>.
/// </summary>
public sealed record PairingTimelineSpec
{
    public const double StageWidth = 344.0;
    public const double StageHeight = 130.0;

    public const double LoupeLeft = 170.0;
    public const double LoupeTop = 10.0;
    public const double LoupeWidth = 162.0;
    public const double LoupeHeight = 110.0;

    /// <summary>Shared 3/4 oblique pivot &amp; tilt angle for all magnified right-hand loupe drawings.</summary>
    public const double LoupePivotX = 251.0;
    public const double LoupeWirelessPivotY = 71.0;
    public const double LoupeWiredPivotY = 78.0;
    public const double LoupeTiltDegrees = -8.0;

    /// <summary>Transforms a local point along the angled hardware plane into 344x130 stage coordinates.</summary>
    public static StagePoint FromLoupeLocal(double localX, double localY, double pivotY = LoupeWirelessPivotY)
    {
        double rad = LoupeTiltDegrees * Math.PI / 180.0;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);
        return new StagePoint(
            LoupePivotX + (localX * cos) - (localY * sin),
            pivotY + (localX * sin) + (localY * cos));
    }

    public required PairingControllerModel Model { get; init; }
    public required PairingDemoMode EffectiveMode { get; init; }
    public required PairingActorKind Actor { get; init; }

    /// <summary>Total seamless loop duration in seconds.</summary>
    public required double CycleSeconds { get; init; }

    /// <summary>Optional pre-action split window (used by Joy-Con 2 to separate L and R halves).</summary>
    public double SplitStart { get; init; }
    public double SplitEnd { get; init; }

    /// <summary>Actor glides from TargetPoint + ActorStartOffset to TargetPoint inside the right loupe.</summary>
    public required double ApproachStart { get; init; }
    public required double ApproachEnd { get; init; }

    /// <summary>Actor depresses button or seats USB-C connector into port.</summary>
    public required double PressStart { get; init; }
    public required double PressEnd { get; init; }

    /// <summary>Hold / seated dwell window driving hold arc and ripple rings.</summary>
    public required double HoldStart { get; init; }
    public required double HoldEnd { get; init; }

    /// <summary>Actor lifts away and fades cleanly before next loop.</summary>
    public required double ReleaseStart { get; init; }
    public required double ReleaseEnd { get; init; }

    /// <summary>Time window during which player LEDs illuminate or chase.</summary>
    public required double LedActiveStart { get; init; }
    public required double LedActiveEnd { get; init; }

    /// <summary>Seconds per LED chase step (smaller = faster sweep).</summary>
    public required double LedStepSeconds { get; init; }

    public required LedChasePattern LedPattern { get; init; }

    /// <summary>Primary LED illumination color (default: Nintendo pairing green #34C759).</summary>
    public RgbColor LedColor { get; init; } = new(0x34, 0xC7, 0x59);

    /// <summary>Interactive focus / press ripple accent color (default: Apple blue #007AFF).</summary>
    public RgbColor AccentColor { get; init; } = new(0x00, 0x7A, 0xFF);

    /// <summary>Target button or port coordinate inside the right loupe (344x130 space).</summary>
    public required StagePoint TargetPoint { get; init; }

    /// <summary>Starting offset relative to TargetPoint before approach.</summary>
    public required StagePoint ActorStartOffset { get; init; }

    /// <summary>Vertical/axial press travel in stage pixels.</summary>
    public required double PressDepth { get; init; }

    /// <summary>Finger presentation angle in degrees (ignored for vertical USB-C plug).</summary>
    public double ActorAngleDegrees { get; init; } = -18.0;

    /// <summary>Maximum subtle spring nudge applied to the magnified hardware bar on press/plug-in.</summary>
    public double ChassisNudgeDepth { get; init; } = 1.2;

    /// <summary>Focus anchor point on the left full-body silhouette linked to the right loupe.</summary>
    public required StagePoint OverviewFocusPoint { get; init; }

    /// <summary>Enlarged LED positions inside the right loupe (empty for Pro 1 whose LEDs live on the bottom rim).</summary>
    public required IReadOnlyList<StagePoint> LoupeLedPositions { get; init; }

    /// <summary>Live synced LED positions on the left full-body silhouette (4 LEDs, or 8 for split Joy-Con 2 L+R).</summary>
    public required IReadOnlyList<StagePoint> OverviewLedPositions { get; init; }

    /// <summary>Ripple repeat period while held (seconds). 0 = single impulse on snap-in.</summary>
    public double RippleRepeatSeconds { get; init; } = 1.15;

    /// <summary>Whether to draw the circular hold-progress arc around the target button.</summary>
    public bool ShowHoldArc { get; init; } = true;

    /// <summary>Whether this controller visually splits apart into Left &amp; Right halves.</summary>
    public bool SupportsSplitHalves => SplitEnd > SplitStart;
}

/// <summary>
/// Per-frame evaluated visual parameters consumed by the WPF vector renderer.
/// </summary>
public sealed record PairingFrameState
{
    public required double ElapsedInCycle { get; init; }
    public required double NormalizedCycle { get; init; }
    public required double SplitProgress { get; init; }
    public required StagePoint ActorPosition { get; init; }
    public required double ActorOpacity { get; init; }
    public required double PressAmount { get; init; }
    public required double HoldProgress { get; init; }
    public required double RippleProgress { get; init; }
    public required double ChassisNudgeY { get; init; }
    public required double[] LedIntensities { get; init; }
}

/// <summary>
/// Central catalog of unified programmable pairing animations and deterministic frame evaluator.
/// All three controllers share the same left-context + right-loupe layout and synchronized LEDs.
/// </summary>
public static class PairingAnimationCatalog
{
    private static readonly int[] BackAndForthSequence = [0, 1, 2, 3, 2, 1];
    private static readonly int[] LeftToRightSequence = [0, 1, 2, 3];

    public static readonly RgbColor NintendoGreen = new(0x34, 0xC7, 0x59);
    public static readonly RgbColor AppleBlue = new(0x00, 0x7A, 0xFF);

    /// <summary>
    /// Switch 2 Pro wireless pairing:
    /// Left: full Switch 2 Pro silhouette with top focus ring + top 4 chasing green LEDs.
    /// Right loupe: magnified top edge (SYNC + USB-C + 4 top LEDs) with finger hold animation.
    /// </summary>
    public static PairingTimelineSpec Switch2ProWireless { get; } = new()
    {
        Model = PairingControllerModel.Switch2Pro,
        EffectiveMode = PairingDemoMode.Wireless,
        Actor = PairingActorKind.Finger,
        CycleSeconds = 4.2,
        ApproachStart = 0.08,
        ApproachEnd = 0.72,
        PressStart = 0.72,
        PressEnd = 0.92,
        HoldStart = 0.92,
        HoldEnd = 3.25,
        ReleaseStart = 3.25,
        ReleaseEnd = 3.82,
        LedActiveStart = 1.18,
        LedActiveEnd = 3.68,
        LedStepSeconds = 0.17,
        LedPattern = LedChasePattern.BackAndForth,
        LedColor = NintendoGreen,
        AccentColor = AppleBlue,
        TargetPoint = PairingTimelineSpec.FromLoupeLocal(-25.0, -4.0),
        ActorStartOffset = new StagePoint(-12.0, -28.0),
        PressDepth = 2.8,
        ActorAngleDegrees = -18.0,
        ChassisNudgeDepth = 1.1,
        OverviewFocusPoint = new StagePoint(69.5, 26.2),
        LoupeLedPositions =
        [
            PairingTimelineSpec.FromLoupeLocal(-12.0, 8.0),
            PairingTimelineSpec.FromLoupeLocal(-4.0, 8.0),
            PairingTimelineSpec.FromLoupeLocal(4.0, 8.0),
            PairingTimelineSpec.FromLoupeLocal(12.0, 8.0)
        ],
        OverviewLedPositions =
        [
            new StagePoint(73.7, 27.6),
            new StagePoint(77.9, 27.6),
            new StagePoint(82.1, 27.6),
            new StagePoint(86.3, 27.6)
        ],
        RippleRepeatSeconds = 1.15,
        ShowHoldArc = true
    };

    /// <summary>
    /// Switch 2 Pro wired USB-C connection:
    /// Left: full Switch 2 Pro silhouette with top USB-C focus + top LED #1 steady green.
    /// Right loupe: magnified top edge with minimalist USB-C plug docking into the port.
    /// </summary>
    public static PairingTimelineSpec Switch2ProWiredUsb { get; } = new()
    {
        Model = PairingControllerModel.Switch2Pro,
        EffectiveMode = PairingDemoMode.WiredUsb,
        Actor = PairingActorKind.UsbCCable,
        CycleSeconds = 3.5,
        ApproachStart = 0.10,
        ApproachEnd = 0.90,
        PressStart = 0.90,
        PressEnd = 1.10,
        HoldStart = 1.10,
        HoldEnd = 2.75,
        ReleaseStart = 2.75,
        ReleaseEnd = 3.22,
        LedActiveStart = 1.14,
        LedActiveEnd = 2.95,
        LedStepSeconds = 0.20,
        LedPattern = LedChasePattern.SolidFirst,
        LedColor = NintendoGreen,
        AccentColor = AppleBlue,
        TargetPoint = PairingTimelineSpec.FromLoupeLocal(0.0, -8.5, PairingTimelineSpec.LoupeWiredPivotY),
        ActorStartOffset = new StagePoint(-5.5, -37.0),
        PressDepth = 4.4,
        ActorAngleDegrees = PairingTimelineSpec.LoupeTiltDegrees,
        ChassisNudgeDepth = 1.5,
        OverviewFocusPoint = new StagePoint(80.0, 26.2),
        LoupeLedPositions =
        [
            PairingTimelineSpec.FromLoupeLocal(-12.0, 8.0, PairingTimelineSpec.LoupeWiredPivotY),
            PairingTimelineSpec.FromLoupeLocal(-4.0, 8.0, PairingTimelineSpec.LoupeWiredPivotY),
            PairingTimelineSpec.FromLoupeLocal(4.0, 8.0, PairingTimelineSpec.LoupeWiredPivotY),
            PairingTimelineSpec.FromLoupeLocal(12.0, 8.0, PairingTimelineSpec.LoupeWiredPivotY)
        ],
        OverviewLedPositions =
        [
            new StagePoint(73.7, 27.6),
            new StagePoint(77.9, 27.6),
            new StagePoint(82.1, 27.6),
            new StagePoint(86.3, 27.6)
        ],
        RippleRepeatSeconds = 0.0,
        ShowHoldArc = false
    };

    /// <summary>
    /// Joy-Con 2 (split L + R) wireless pairing:
    /// Left: Joy-Con 2 L and R animate splitting outward to expose both inner magnetic rails,
    /// with live synced green LEDs chasing along both L and R inner rails.
    /// Right loupe: magnified inner magnetic rail (SL, SYNC, 4 rail LEDs, SR) with finger hold.
    /// </summary>
    public static PairingTimelineSpec JoyCon2Wireless { get; } = new()
    {
        Model = PairingControllerModel.JoyCon2,
        EffectiveMode = PairingDemoMode.Wireless,
        Actor = PairingActorKind.Finger,
        CycleSeconds = 4.6,
        SplitStart = 0.08,
        SplitEnd = 0.66,
        ApproachStart = 0.42,
        ApproachEnd = 1.04,
        PressStart = 1.04,
        PressEnd = 1.24,
        HoldStart = 1.24,
        HoldEnd = 3.55,
        ReleaseStart = 3.55,
        ReleaseEnd = 4.12,
        LedActiveStart = 1.48,
        LedActiveEnd = 3.98,
        LedStepSeconds = 0.17,
        LedPattern = LedChasePattern.BackAndForth,
        LedColor = NintendoGreen,
        AccentColor = AppleBlue,
        TargetPoint = PairingTimelineSpec.FromLoupeLocal(-18.0, -0.7),
        ActorStartOffset = new StagePoint(-12.0, -28.0),
        PressDepth = 2.8,
        ActorAngleDegrees = -18.0,
        ChassisNudgeDepth = 1.1,
        OverviewFocusPoint = new StagePoint(97.0, 82.0),
        LoupeLedPositions =
        [
            PairingTimelineSpec.FromLoupeLocal(-2.5, 15.5),
            PairingTimelineSpec.FromLoupeLocal(4.5, 15.5),
            PairingTimelineSpec.FromLoupeLocal(11.5, 15.5),
            PairingTimelineSpec.FromLoupeLocal(18.5, 15.5)
        ],
        // Evaluated dynamically with SplitProgress in renderer; base split positions stored for validation
        OverviewLedPositions =
        [
            new StagePoint(63.0, 55.5),
            new StagePoint(63.0, 61.0),
            new StagePoint(63.0, 66.5),
            new StagePoint(63.0, 72.0),
            new StagePoint(97.0, 55.5),
            new StagePoint(97.0, 61.0),
            new StagePoint(97.0, 66.5),
            new StagePoint(97.0, 72.0)
        ],
        RippleRepeatSeconds = 1.15,
        ShowHoldArc = true
    };

    /// <summary>
    /// Switch Pro (Pro 1) wireless pairing:
    /// Left: full Switch Pro silhouette (identical scale to Pro 2) with top SYNC focus ring
    /// and classic 4 bottom-rim green LEDs chasing brightly.
    /// Right loupe: magnified top edge (SYNC + USB-C) with exact same finger hold animation.
    /// </summary>
    public static PairingTimelineSpec Switch1ProWireless { get; } = new()
    {
        Model = PairingControllerModel.Switch1Pro,
        EffectiveMode = PairingDemoMode.Wireless,
        Actor = PairingActorKind.Finger,
        CycleSeconds = 4.2,
        ApproachStart = 0.08,
        ApproachEnd = 0.72,
        PressStart = 0.72,
        PressEnd = 0.92,
        HoldStart = 0.92,
        HoldEnd = 3.25,
        ReleaseStart = 3.25,
        ReleaseEnd = 3.82,
        LedActiveStart = 1.18,
        LedActiveEnd = 3.68,
        LedStepSeconds = 0.17,
        LedPattern = LedChasePattern.BackAndForth,
        LedColor = NintendoGreen,
        AccentColor = AppleBlue,
        TargetPoint = PairingTimelineSpec.FromLoupeLocal(-22.0, 0.0),
        ActorStartOffset = new StagePoint(-12.0, -28.0),
        PressDepth = 2.8,
        ActorAngleDegrees = -18.0,
        ChassisNudgeDepth = 1.1,
        OverviewFocusPoint = new StagePoint(69.5, 27.5),
        LoupeLedPositions = [],
        OverviewLedPositions =
        [
            new StagePoint(71.5, 71.2),
            new StagePoint(77.2, 71.2),
            new StagePoint(82.8, 71.2),
            new StagePoint(88.5, 71.2)
        ],
        RippleRepeatSeconds = 1.15,
        ShowHoldArc = true
    };

    /// <summary>
    /// Switch Pro (Pro 1) wired USB-C connection:
    /// Left: full Switch Pro silhouette with top USB-C focus + bottom LED #1 steady green.
    /// Right loupe: magnified top edge with minimalist USB-C plug docking into the port.
    /// </summary>
    public static PairingTimelineSpec Switch1ProWiredUsb { get; } = new()
    {
        Model = PairingControllerModel.Switch1Pro,
        EffectiveMode = PairingDemoMode.WiredUsb,
        Actor = PairingActorKind.UsbCCable,
        CycleSeconds = 3.5,
        ApproachStart = 0.10,
        ApproachEnd = 0.90,
        PressStart = 0.90,
        PressEnd = 1.10,
        HoldStart = 1.10,
        HoldEnd = 2.75,
        ReleaseStart = 2.75,
        ReleaseEnd = 3.22,
        LedActiveStart = 1.14,
        LedActiveEnd = 2.95,
        LedStepSeconds = 0.20,
        LedPattern = LedChasePattern.SolidFirst,
        LedColor = NintendoGreen,
        AccentColor = AppleBlue,
        TargetPoint = PairingTimelineSpec.FromLoupeLocal(4.0, -4.5, PairingTimelineSpec.LoupeWiredPivotY),
        ActorStartOffset = new StagePoint(-5.5, -39.0),
        PressDepth = 4.4,
        ActorAngleDegrees = PairingTimelineSpec.LoupeTiltDegrees,
        ChassisNudgeDepth = 1.5,
        OverviewFocusPoint = new StagePoint(80.0, 27.5),
        LoupeLedPositions = [],
        OverviewLedPositions =
        [
            new StagePoint(71.5, 71.2),
            new StagePoint(77.2, 71.2),
            new StagePoint(82.8, 71.2),
            new StagePoint(88.5, 71.2)
        ],
        RippleRepeatSeconds = 0.0,
        ShowHoldArc = false
    };

    /// <summary>
    /// Resolves the active timeline specification for the given model and connection mode.
    /// Joy-Con 2 is wireless-only, so WiredUsb gracefully resolves to its wireless split rail sync spec.
    /// </summary>
    public static PairingTimelineSpec GetSpec(PairingControllerModel model, PairingDemoMode mode) =>
        (model, mode) switch
        {
            (PairingControllerModel.Switch2Pro, PairingDemoMode.WiredUsb) => Switch2ProWiredUsb,
            (PairingControllerModel.Switch2Pro, _) => Switch2ProWireless,
            (PairingControllerModel.JoyCon2, _) => JoyCon2Wireless,
            (PairingControllerModel.Switch1Pro, PairingDemoMode.WiredUsb) => Switch1ProWiredUsb,
            _ => Switch1ProWireless
        };

    /// <summary>
    /// Pure deterministic frame evaluation at any timestamp (loops smoothly modulo CycleSeconds).
    /// </summary>
    public static PairingFrameState Evaluate(PairingTimelineSpec spec, double elapsedSeconds)
    {
        double cycle = Math.Max(0.5, spec.CycleSeconds);
        double t = elapsedSeconds % cycle;
        if (t < 0)
        {
            t += cycle;
        }

        // 0. Optional Joy-Con 2 split separation (opens at start, glides back gently at tail)
        double splitProgress = 0.0;
        if (spec.SupportsSplitHalves)
        {
            if (t < spec.SplitStart)
            {
                splitProgress = 0.0;
            }
            else if (t < spec.SplitEnd)
            {
                splitProgress = EaseOutCubic(RemapClamp(t, spec.SplitStart, spec.SplitEnd));
            }
            else if (t < spec.ReleaseEnd)
            {
                splitProgress = 1.0;
            }
            else
            {
                double closeT = RemapClamp(t, spec.ReleaseEnd, cycle - 0.08);
                splitProgress = 1.0 - EaseInOutCubic(closeT);
            }
        }

        // 1. Actor position & opacity across Approach -> Press -> Hold -> Release
        double approachT = RemapClamp(t, spec.ApproachStart, spec.ApproachEnd);
        double pressT = RemapClamp(t, spec.PressStart, spec.PressEnd);
        double releaseT = RemapClamp(t, spec.ReleaseStart, spec.ReleaseEnd);

        double approachEase = EaseOutCubic(approachT);
        double pressEase = EaseInOutCubic(pressT);

        double startX = spec.TargetPoint.X + spec.ActorStartOffset.X;
        double startY = spec.TargetPoint.Y + spec.ActorStartOffset.Y;

        double actorX;
        double actorY;
        double actorOpacity;
        double pressAmount;

        if (t < spec.ApproachStart)
        {
            actorX = startX;
            actorY = startY;
            actorOpacity = 0.0;
            pressAmount = 0.0;
        }
        else if (t < spec.PressStart)
        {
            actorX = Lerp(startX, spec.TargetPoint.X, approachEase);
            actorY = Lerp(startY, spec.TargetPoint.Y, approachEase);
            actorOpacity = EaseOutCubic(Math.Clamp(approachT * 2.4, 0.0, 1.0));
            pressAmount = 0.0;
        }
        else if (t < spec.ReleaseStart)
        {
            pressAmount = t < spec.PressEnd ? pressEase : 1.0;
            double microBreathe = spec.Actor == PairingActorKind.Finger && t >= spec.HoldStart
                ? Math.Sin((t - spec.HoldStart) * Math.PI * 1.4) * 0.22
                : 0.0;
            actorX = spec.TargetPoint.X;
            actorY = spec.TargetPoint.Y + (spec.PressDepth * pressAmount) + microBreathe;
            actorOpacity = 1.0;
        }
        else if (t <= spec.ReleaseEnd)
        {
            double liftPhase = Math.Clamp(releaseT * 1.6, 0.0, 1.0);
            pressAmount = 1.0 - EaseOutCubic(liftPhase);
            double exitMove = EaseInOutCubic(Math.Clamp((releaseT - 0.12) / 0.88, 0.0, 1.0));
            actorX = Lerp(spec.TargetPoint.X, startX, exitMove * 0.68);
            actorY = Lerp(spec.TargetPoint.Y + (spec.PressDepth * pressAmount), startY, exitMove * 0.68);
            actorOpacity = 1.0 - EaseInCubic(Math.Clamp((releaseT - 0.20) / 0.80, 0.0, 1.0));
        }
        else
        {
            actorX = startX;
            actorY = startY;
            actorOpacity = 0.0;
            pressAmount = 0.0;
        }

        // 2. Hold progress ring (0 -> 1 over Hold window)
        double holdProgress = 0.0;
        if (spec.ShowHoldArc && t >= spec.HoldStart && t < spec.ReleaseStart)
        {
            holdProgress = EaseOutQuad(RemapClamp(t, spec.HoldStart, spec.HoldEnd));
        }

        // 3. Expanding accent ripple ring around target point
        double rippleProgress = -1.0;
        if (t >= spec.PressEnd && t < spec.ReleaseStart)
        {
            double sincePress = t - spec.PressEnd;
            if (spec.RippleRepeatSeconds > 0.05)
            {
                double waveTime = sincePress % spec.RippleRepeatSeconds;
                double waveNorm = waveTime / Math.Min(0.85, spec.RippleRepeatSeconds);
                if (waveNorm <= 1.0)
                {
                    rippleProgress = EaseOutCubic(waveNorm);
                }
            }
            else if (sincePress <= 0.72)
            {
                rippleProgress = EaseOutCubic(sincePress / 0.72);
            }
        }

        // 4. Subtle hardware spring nudge upon press / USB snap-in
        double chassisNudgeY = 0.0;
        if (t >= spec.PressStart && t < spec.ReleaseStart)
        {
            if (spec.Actor == PairingActorKind.UsbCCable)
            {
                double sinceImpact = t - spec.PressStart;
                if (sinceImpact < 0.45)
                {
                    double decay = Math.Exp(-sinceImpact * 9.5);
                    chassisNudgeY = spec.ChassisNudgeDepth * Math.Sin(sinceImpact * Math.PI * 4.5) * decay;
                    if (chassisNudgeY < 0)
                    {
                        chassisNudgeY *= 0.35;
                    }
                }
            }
            else
            {
                chassisNudgeY = spec.ChassisNudgeDepth * pressAmount;
            }
        }
        else if (t >= spec.ReleaseStart && t <= spec.ReleaseEnd)
        {
            chassisNudgeY = spec.Actor == PairingActorKind.Finger
                ? spec.ChassisNudgeDepth * pressAmount
                : 0.0;
        }

        // 5. Four-LED smooth chasing / solid intensities (always 4 logical channels)
        double[] leds = EvaluateLeds(spec, t);

        return new PairingFrameState
        {
            ElapsedInCycle = t,
            NormalizedCycle = t / cycle,
            SplitProgress = Math.Clamp(splitProgress, 0.0, 1.0),
            ActorPosition = new StagePoint(actorX, actorY),
            ActorOpacity = Math.Clamp(actorOpacity, 0.0, 1.0),
            PressAmount = Math.Clamp(pressAmount, 0.0, 1.0),
            HoldProgress = Math.Clamp(holdProgress, 0.0, 1.0),
            RippleProgress = rippleProgress,
            ChassisNudgeY = chassisNudgeY,
            LedIntensities = leds
        };
    }

    private static double[] EvaluateLeds(PairingTimelineSpec spec, double t)
    {
        var intensities = new double[4];
        if (t < spec.LedActiveStart || t > spec.LedActiveEnd)
        {
            return intensities;
        }

        double fadeIn = EaseOutCubic(RemapClamp(t, spec.LedActiveStart, spec.LedActiveStart + 0.14));
        double fadeOut = 1.0 - EaseInCubic(RemapClamp(t, spec.LedActiveEnd - 0.24, spec.LedActiveEnd));
        double envelope = Math.Clamp(Math.Min(fadeIn, fadeOut), 0.0, 1.0);

        if (spec.LedPattern == LedChasePattern.SolidFirst)
        {
            double breathe = 0.86 + 0.14 * Math.Sin((t - spec.LedActiveStart) * Math.PI * 1.6);
            intensities[0] = Math.Clamp(envelope * breathe, 0.0, 1.0);
            return intensities;
        }

        int[] seq = spec.LedPattern == LedChasePattern.LeftToRight
            ? LeftToRightSequence
            : BackAndForthSequence;

        double stepDuration = Math.Max(0.06, spec.LedStepSeconds);
        double continuousStep = (t - spec.LedActiveStart) / stepDuration;
        int currentSeqIdx = (int)Math.Floor(continuousStep);
        double frac = continuousStep - currentSeqIdx;

        int activeLed = seq[currentSeqIdx % seq.Length];
        int prevLed = currentSeqIdx > 0 ? seq[(currentSeqIdx - 1) % seq.Length] : -1;
        int prev2Led = currentSeqIdx > 1 ? seq[(currentSeqIdx - 2) % seq.Length] : -1;

        double attack = EaseOutQuad(Math.Clamp(frac * 2.6, 0.0, 1.0));
        intensities[activeLed] = Math.Max(intensities[activeLed], attack * envelope);

        if (prevLed >= 0)
        {
            double trail = (1.0 - EaseOutQuad(frac)) * 0.62;
            intensities[prevLed] = Math.Max(intensities[prevLed], trail * envelope);
        }

        if (prev2Led >= 0)
        {
            double afterglow = (1.0 - frac) * 0.18;
            intensities[prev2Led] = Math.Max(intensities[prev2Led], afterglow * envelope);
        }

        return intensities;
    }

    public static double EaseOutCubic(double x)
    {
        double c = Math.Clamp(x, 0.0, 1.0);
        double inv = 1.0 - c;
        return 1.0 - (inv * inv * inv);
    }

    public static double EaseInCubic(double x)
    {
        double c = Math.Clamp(x, 0.0, 1.0);
        return c * c * c;
    }

    public static double EaseInOutCubic(double x)
    {
        double c = Math.Clamp(x, 0.0, 1.0);
        return c < 0.5
            ? 4.0 * c * c * c
            : 1.0 - Math.Pow(-2.0 * c + 2.0, 3.0) / 2.0;
    }

    public static double EaseOutQuad(double x)
    {
        double c = Math.Clamp(x, 0.0, 1.0);
        return 1.0 - ((1.0 - c) * (1.0 - c));
    }

    private static double RemapClamp(double value, double start, double end)
    {
        if (end <= start)
        {
            return value >= end ? 1.0 : 0.0;
        }
        return Math.Clamp((value - start) / (end - start), 0.0, 1.0);
    }

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);
}
