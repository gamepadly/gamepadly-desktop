using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Gamepadly.Desktop.Core.PairingGuide;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfFlowDirection = System.Windows.FlowDirection;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfPen = System.Windows.Media.Pen;
using WpfPoint = System.Windows.Point;

namespace Gamepadly.Desktop.App.PairingGuide;

/// <summary>
/// Shared monochrome industrial-blueprint vector art matching Gamepadly's homepage HeroControllerTrio
/// language, rendered in one unified 344x130 two-zone architecture across all 3 controllers:
/// - Left zone: full hardware silhouette context (with animated L+R split for Joy-Con 2) and synced live LEDs.
/// - Right zone: clipped magnified edge/rail detail loupe with unified finger / USB-C plug choreography.
/// </summary>
internal static class ControllerVectorGeometry
{
    public const double CardIconWidth = 240.0;
    public const double CardIconHeight = 160.0;

    // Shared monochrome hardware blueprint palette (matches HeroControllerTrio.tsx)
    private static readonly WpfColor InkColor = WpfColor.FromRgb(0x1C, 0x1C, 0x1E);
    private static readonly WpfColor SubtleColor = WpfColor.FromRgb(0x8E, 0x8E, 0x93);
    private static readonly WpfColor MutedLineColor = WpfColor.FromRgb(0xC7, 0xC7, 0xCC);
    private static readonly WpfColor BodyFillColor = WpfColor.FromRgb(0xFF, 0xFF, 0xFF);
    private static readonly WpfColor LoupeBgColor = WpfColor.FromRgb(0xF8, 0xF8, 0xFA);
    private static readonly WpfColor PanelFillColor = WpfColor.FromRgb(0xF2, 0xF2, 0xF7);
    private static readonly WpfColor SaddleFillColor = WpfColor.FromRgb(0xEC, 0xEC, 0xF1);
    private static readonly WpfColor BumperFillColor = WpfColor.FromRgb(0xE8, 0xE8, 0xEE);
    private static readonly WpfColor LedOffColor = WpfColor.FromRgb(0xD2, 0xD2, 0xDA);

    private static readonly SolidColorBrush InkBrush = FreezeBrush(InkColor);
    private static readonly SolidColorBrush SubtleBrush = FreezeBrush(SubtleColor);
    private static readonly SolidColorBrush SubtleSoftBrush = FreezeBrush(WpfColor.FromArgb(0x66, 0x8E, 0x8E, 0x93));
    private static readonly SolidColorBrush BodyBrush = FreezeBrush(BodyFillColor);
    private static readonly SolidColorBrush LoupeBgBrush = FreezeBrush(LoupeBgColor);
    private static readonly SolidColorBrush PanelBrush = FreezeBrush(PanelFillColor);
    private static readonly SolidColorBrush SaddleBrush = FreezeBrush(SaddleFillColor);
    private static readonly SolidColorBrush BumperBrush = FreezeBrush(BumperFillColor);
    private static readonly SolidColorBrush LedOffBrush = FreezeBrush(LedOffColor);
    private static readonly SolidColorBrush ShadowBrush = FreezeBrush(WpfColor.FromArgb(0x12, 0x1C, 0x1C, 0x1E));
    private static readonly SolidColorBrush FingerShadowBrush = FreezeBrush(WpfColor.FromArgb(0x18, 0x1C, 0x1C, 0x1E));
    private static readonly SolidColorBrush HairlineBrush = FreezeBrush(WpfColor.FromRgb(0xE5, 0xE5, 0xEA));
    private static readonly SolidColorBrush LeaderBrush = FreezeBrush(MutedLineColor);

    // Muted monochrome palette for an unconnected Joy-Con 2 half when only one side is linked
    private static readonly SolidColorBrush InactiveStrokeBrush = FreezeBrush(WpfColor.FromRgb(0xB4, 0xB4, 0xBC));
    private static readonly SolidColorBrush InactiveSubtleBrush = FreezeBrush(WpfColor.FromRgb(0xCE, 0xCE, 0xD5));
    private static readonly SolidColorBrush InactiveBodyBrush = FreezeBrush(WpfColor.FromRgb(0xF3, 0xF3, 0xF7));
    private static readonly SolidColorBrush InactivePanelBrush = FreezeBrush(WpfColor.FromRgb(0xE8, 0xE8, 0xEE));
    private static readonly SolidColorBrush InactiveBumperBrush = FreezeBrush(WpfColor.FromRgb(0xE2, 0xE2, 0xE9));

    private static readonly Typeface MicroLabelTypeface = new(
        new WpfFontFamily("Segoe UI"),
        FontStyles.Normal,
        FontWeights.SemiBold,
        FontStretches.Normal);

    // Calibrated Switch Pro silhouette from Gamepadly HeroControllerTrio.tsx (240x160 space)
    private static readonly Geometry SwitchProOuterGeo = FreezeGeo(
        "M84,28 H156 C177,28 192,38 197,58 C201,78 200,105 192,125 C187,136 177,139 168,133 C161,128 156,112 150,101 C146,95 138,94.5 120,94.5 C102,94.5 94,95 90,101 C84,112 79,128 72,133 C63,139 53,136 48,125 C40,105 39,78 43,58 C48,38 63,28 84,28 Z");

    private static readonly Geometry SwitchProLeftBumperGeo = FreezeGeo(
        "M54,37.5 C60,29.5 71,25.5 90,25.5 L90,28.5 C73,28.5 62,31.5 56,38.5 Z");

    private static readonly Geometry SwitchProRightBumperGeo = FreezeGeo(
        "M186,37.5 C180,29.5 169,25.5 150,25.5 L150,28.5 C167,28.5 178,31.5 184,38.5 Z");

    private static readonly Geometry SwitchProLeftGripGeo = FreezeGeo("M36,59 L89,104 L76,144 L34,144 Z");
    private static readonly Geometry SwitchProRightGripGeo = FreezeGeo("M204,59 L151,104 L164,144 L206,144 Z");

    // Switch 2 Pro continuous wide U-shaped faceplate seam with generous sweeping lower corners matching real hardware
    private static readonly Geometry Pro2FaceplateContourGeo = FreezeGeo(
        "M46.5,44 C44.5,52 44.5,60 44.5,64 C44.5,84 60,92.5 90,92.5 H150 C180,92.5 195.5,84 195.5,64 C195.5,60 195.5,52 193.5,44");

    private static readonly Geometry Pro2WraparoundGripGeo = FreezeGeo(
        "M34,44 H46.5 C44.5,52 44.5,60 44.5,64 C44.5,84 60,92.5 90,92.5 H150 C180,92.5 195.5,84 195.5,64 C195.5,60 195.5,52 193.5,44 H206 V146 H34 Z");

    private static readonly Geometry SwitchProDpadGeo = FreezeGeo(
        "M88.2,66.8 H95.8 V74.2 H103.2 V81.8 H95.8 V89.2 H88.2 V81.8 H80.8 V74.2 H88.2 Z");

    // Joy-Con 2 Left & Right silhouettes (240x160 space, fuller balanced proportions)
    private static readonly Geometry JoyCon2LeftBodyGeo = FreezeGeo(
        "M80,22 H103 C106,22 108,24 108,27 V133 C108,136 106,138 103,138 H80 C63,138 53,125 53,108 V52 C53,35 63,22 80,22 Z");

    private static readonly Geometry JoyCon2RightBodyGeo = FreezeGeo(
        "M160,22 H137 C134,22 132,24 132,27 V133 C132,136 134,138 137,138 H160 C177,138 187,125 187,108 V52 C187,35 177,22 160,22 Z");

    private static readonly Geometry JoyCon2LeftBumperGeo = FreezeGeo(
        "M55,41 C58.5,27 69,19 87,18.5 V22 C71,22.5 61.5,29 58,41.5 Z");

    private static readonly Geometry JoyCon2RightBumperGeo = FreezeGeo(
        "M185,41 C181.5,27 171,19 153,18.5 V22 C169,22.5 178.5,29 182,41.5 Z");

    // Sleek Apple/Nintendo guide pointing hand (slender index fingertip at 0,0; articulated tucked fingers & clean wrist fade)
    private static readonly Geometry FingerBodyGeo = FreezeGeo(
        "M-3.6,-4.2 C-3.6,-1.1 -2.0,0 0,0 C2.0,0 3.6,-1.1 3.6,-4.2 L3.8,-19.8 C4.0,-16.6 8.6,-16.6 8.8,-19.8 C9.0,-17.2 13.0,-17.2 13.2,-20.2 C13.4,-18.0 17.0,-18.4 17.0,-21.8 C17.0,-27.5 15.2,-33.5 12.6,-38.8 L11.4,-56.0 H-4.2 L-5.2,-36.0 C-7.8,-31.8 -8.8,-27.2 -8.0,-23.0 C-7.3,-19.8 -5.2,-19.2 -3.8,-18.2 Z");

    private static readonly Geometry FingerNailGeo = FreezeGeo(
        "M-2.1,-3.3 C-2.1,-1.5 -1.1,-0.9 0,-0.9 C1.1,-0.9 2.1,-1.5 2.1,-3.3 L2.0,-5.7 C2.0,-6.6 1.1,-7.1 0,-7.1 C-1.1,-7.1 -2.0,-6.6 -2.0,-5.7 Z");

    private static readonly Geometry FingerFoldLinesGeo = FreezeGeo(
        "M3.8,-19.8 V-25.2 M8.8,-19.8 V-24.9 M13.2,-20.2 V-24.4 M-2.1,-13.8 Q0,-12.9 2.1,-13.8");

    // 3/4 oblique sculptural top-shoulder shell for Switch 2 Pro & Switch Pro right loupes (local coords centered at pivot)
    private static readonly Geometry ProObliqueShellGeo = FreezeGeo(
        "M-96,-2 C-84,-15 -66,-18 -38,-16.5 H38 C66,-18 84,-15 96,-2 L102,68 H-102 Z");

    private static readonly Geometry ProObliqueTopCrownGeo = FreezeGeo(
        "M-98,-4 C-84,-16 -66,-18 -38,-16.5 H38 C66,-18 84,-16 98,-4 L98,17.5 C76,14 52,13.5 36,13.5 H-36 C-52,13.5 -76,14 -98,17.5 Z");

    private static readonly Geometry ProObliqueBevelSeamGeo = FreezeGeo(
        "M-94,17 C-74,14 -52,13.5 -36,13.5 H36 C52,13.5 74,14 94,17");

    // Switch 2 Pro angled shoulder wing cuts matching real hardware top plate (separating L/ZL & R/ZR from center plateau)
    private static readonly Geometry Pro2TopWingSeamsGeo = FreezeGeo(
        "M-46,-16.5 L-46,-3 C-46,2 -51,5 -62,7 L-89,12 M46,-16.5 L46,-3 C46,2 51,5 62,7 L89,12");

    private static readonly Geometry ProObliqueZlGeo = FreezeGeo(
        "M-86,-10 C-79,-21 -66,-24 -44,-22 C-41,-21.8 -39,-19.8 -39,-17.5 V-14.5 H-86 Z");

    private static readonly Geometry ProObliqueZrGeo = FreezeGeo(
        "M86,-10 C79,-21 66,-24 44,-22 C41,-21.8 39,-19.8 39,-17.5 V-14.5 H86 Z");

    private static readonly Geometry ProObliqueLBumperGeo = FreezeGeo(
        "M-90,-3 C-81,-13 -65,-16 -43,-15.5 C-40.5,-15.5 -39,-13.8 -39,-11.5 V-5.5 C-39,-3.5 -40.8,-2 -43,-2 C-63,-2 -77,-0.5 -88,3 C-90.5,3.5 -91.5,-1.5 -90,-3 Z");

    private static readonly Geometry ProObliqueRBumperGeo = FreezeGeo(
        "M90,-3 C81,-13 65,-16 43,-15.5 C40.5,-15.5 39,-13.8 39,-11.5 V-5.5 C39,-3.5 40.8,-2 43,-2 C63,-2 77,-0.5 88,3 C90.5,3.5 91.5,-1.5 90,-3 Z");

    // Magnified (~1.48x) Joy-Con 2 (R) inner side macro profile matching real R photo:
    // SL (left) -> SYNC -> center magnetic connector (with centered thumbstick underneath) -> optical sensor -> SR (right, ZR behind upper-right)
    private static readonly Geometry JoyCon2SideZrTriggerGeo = FreezeGeo(
        "M98.0,-14.0 C93.5,-24.0 87.5,-30.5 78.5,-31.2 H69.5 C63.5,-31.2 59.5,-23.5 47.0,-17.5 H98.0 Z");

    private static readonly Geometry JoyCon2SideZrCreaseGeo = FreezeGeo(
        "M83.5,-17.5 C82.5,-23.6 79.5,-28.5 74.8,-30.6");

    private static readonly Geometry JoyCon2SideStickCapGeo = FreezeGeo(
        "M-5.5,28.8 C-5.5,26.1 0.0,25.2 8.0,25.2 C16.0,25.2 21.5,26.1 21.5,28.8 C21.5,31.4 16.0,32.5 8.0,32.5 C0.0,32.5 -5.5,31.4 -5.5,28.8 Z");

    private static readonly WpfPen SubtleLandmarkPen = FreezePen(FreezeBrush(WpfColor.FromRgb(0xD8, 0xD8, 0xDF)), 1.05);

    // Clipped loupe rounded rectangle geometry (x: 170..332, y: 10..120, r=10)
    private static readonly Geometry LoupeClipGeo = FreezeRectGeo(
        new Rect(
            PairingTimelineSpec.LoupeLeft,
            PairingTimelineSpec.LoupeTop,
            PairingTimelineSpec.LoupeWidth,
            PairingTimelineSpec.LoupeHeight),
        10.0);

    // Card icon pens (heavier for small ~62x36 selector thumbnails)
    private static readonly WpfPen CardOutlinePen = FreezePen(InkBrush, 3.2);
    private static readonly WpfPen CardBumperPen = FreezePen(InkBrush, 2.5);
    private static readonly WpfPen CardDetailPen = FreezePen(InkBrush, 2.6);
    private static readonly WpfPen CardSubtlePen = FreezePen(SubtleBrush, 2.1);

    // Inactive Joy-Con 2 half card pens (clean Apple silver-gray for unconnected side)
    private static readonly WpfPen CardInactiveOutlinePen = FreezePen(InactiveStrokeBrush, 3.0);
    private static readonly WpfPen CardInactiveBumperPen = FreezePen(InactiveStrokeBrush, 2.3);
    private static readonly WpfPen CardInactiveDetailPen = FreezePen(InactiveStrokeBrush, 2.4);
    private static readonly WpfPen CardInactiveSubtlePen = FreezePen(InactiveSubtleBrush, 1.9);

    // Left overview silhouette pens (medium weight for ~115x80 blueprint context)
    private static readonly WpfPen OverviewOutlinePen = FreezePen(InkBrush, 2.1);
    private static readonly WpfPen OverviewBumperPen = FreezePen(InkBrush, 1.7);
    private static readonly WpfPen OverviewDetailPen = FreezePen(InkBrush, 1.75);
    private static readonly WpfPen OverviewSubtlePen = FreezePen(SubtleBrush, 1.4);

    // Right magnified loupe pens (crisp 1:1 stage space)
    private static readonly WpfPen StageOutlinePen = FreezePen(InkBrush, 1.7);
    private static readonly WpfPen StageDetailPen = FreezePen(InkBrush, 1.35);
    private static readonly WpfPen StageThinPen = FreezePen(SubtleBrush, 1.15);
    private static readonly WpfPen StageMutedPen = FreezePen(LeaderBrush, 1.0);
    private static readonly WpfPen StageHairlinePen = FreezePen(HairlineBrush, 1.0);
    private static readonly WpfPen FingerStrokePen = FreezePen(InkBrush, 1.5);
    private static readonly WpfPen FingerNailPen = FreezePen(FreezeBrush(WpfColor.FromRgb(0xAE, 0xAE, 0xB2)), 0.95);
    private static readonly WpfPen FingerCreasePen = FreezePen(LeaderBrush, 0.95);
    private static readonly WpfPen SplitArrowPen = FreezePen(SubtleBrush, 1.35);
    private static readonly WpfPen LeaderDashedPen = FreezeDashedPen(LeaderBrush, 1.1, [3.0, 2.5]);

    private static readonly LinearGradientBrush FingerAlphaMask = FreezeLinearMask(0.06, 0.36);
    private static readonly LinearGradientBrush CableAlphaMask = FreezeLinearMask(0.0, 0.38);

    /// <summary>
    /// Draws one of the 3 controller hardware thumbnails inside a 240x160 coordinate space.
    /// For Joy-Con 2, <paramref name="leftActive"/> and <paramref name="rightActive"/> render an unconnected
    /// half in muted gray when only a single side is linked.
    /// </summary>
    public static void DrawCardIcon(
        DrawingContext dc,
        PairingControllerModel model,
        bool leftActive = true,
        bool rightActive = true)
    {
        switch (model)
        {
            case PairingControllerModel.Switch2Pro:
                DrawSwitchProFront(dc, isPro2: true, compactCard: true, drawStaticLeds: true);
                break;

            case PairingControllerModel.JoyCon2:
                DrawJoyCon2CardPair(dc, compactCard: true, splitShiftPx: 0.0, leftActive: leftActive, rightActive: rightActive);
                break;

            default:
                DrawSwitchProFront(dc, isPro2: false, compactCard: true, drawStaticLeds: true);
                break;
        }
    }

    /// <summary>
    /// Renders a unified 344x130 pairing animation frame:
    /// Left: full controller context (split L+R for Joy-Con 2) with synced focus &amp; LEDs.
    /// Center: blueprint leader connector.
    /// Right: magnified hardware edge/rail loupe with finger press or USB-C plug animation.
    /// </summary>
    public static void DrawPairingStageFrame(
        DrawingContext dc,
        PairingTimelineSpec spec,
        PairingFrameState frame,
        double pixelsPerDip)
    {
        WpfColor accent = ToWpfColor(spec.AccentColor);
        WpfColor ledColor = ToWpfColor(spec.LedColor);

        // 1. Left Zone: Full Hardware Overview Context + Synced Live LEDs
        WpfPoint activeFocusAnchor = DrawOverviewZone(dc, spec, frame, accent, ledColor, pixelsPerDip);

        // 2. Center Bridge: Subtle blueprint leader line linking Left hardware focus to Right loupe
        DrawBlueprintLeader(dc, spec.Model, activeFocusAnchor);

        // 3. Right Zone: Clipped Magnified Hardware Action Loupe
        DrawMagnifiedLoupeZone(dc, spec, frame, accent, ledColor, pixelsPerDip);
    }

    private static WpfPoint DrawOverviewZone(
        DrawingContext dc,
        PairingTimelineSpec spec,
        PairingFrameState frame,
        WpfColor accent,
        WpfColor ledColor,
        double pixelsPerDip)
    {
        const double overviewScale = 0.72;
        const double overviewTx = 80.0 - (120.0 * overviewScale); // -6.4

        if (spec.Model == PairingControllerModel.JoyCon2)
        {
            const double overviewTy = 8.0;
            // Animates from tight paired stance (-3.0px) smoothly outward to split L / R (+8.5px)
            double splitShiftStage = -3.0 + (11.5 * frame.SplitProgress);
            double splitShiftLocal = splitShiftStage / overviewScale;

            // Ground shadow beneath split pair
            dc.DrawEllipse(ShadowBrush, null, new WpfPoint(44.0 - (splitShiftStage * 0.6), 111.0), 20.0, 3.2);
            dc.DrawEllipse(ShadowBrush, null, new WpfPoint(116.0 + (splitShiftStage * 0.6), 111.0), 20.0, 3.2);

            dc.PushTransform(new TranslateTransform(overviewTx, overviewTy));
            dc.PushTransform(new ScaleTransform(overviewScale, overviewScale));
            try
            {
                DrawJoyCon2CardPair(dc, compactCard: false, splitShiftPx: splitShiftLocal);
            }
            finally
            {
                dc.Pop();
                dc.Pop();
            }

            // Crisp L and R labels tracking each split half cleanly underneath
            double leftCenterX = overviewTx + ((82.0 - splitShiftLocal) * overviewScale);
            double rightCenterX = overviewTx + ((158.0 + splitShiftLocal) * overviewScale);
            DrawCenteredLabel(dc, "L", new WpfPoint(leftCenterX, 118.0), 9.0, SubtleBrush, pixelsPerDip);
            DrawCenteredLabel(dc, "R", new WpfPoint(rightCenterX, 118.0), 9.0, SubtleBrush, pixelsPerDip);

            // Subtle outward split chevron arrows inside the central gap once split opens
            if (frame.SplitProgress > 0.12)
            {
                double arrowOpacity = Math.Clamp((frame.SplitProgress - 0.12) / 0.5, 0.0, 1.0) * 0.78;
                double arrowSpread = 2.4 + (3.6 * frame.SplitProgress);
                dc.PushOpacity(arrowOpacity);
                try
                {
                    DrawSplitChevron(dc, new WpfPoint(80.0 - arrowSpread, 64.0), pointLeft: true);
                    DrawSplitChevron(dc, new WpfPoint(80.0 + arrowSpread, 64.0), pointLeft: false);
                }
                finally
                {
                    dc.Pop();
                }
            }

            // Live inner-rail LEDs (vertically centered with connector) + SYNC focus dots (lower-mid) matching real Joy-Con 2
            double leftRailX = overviewTx + ((108.0 - splitShiftLocal) * overviewScale);
            double rightRailX = overviewTx + ((132.0 + splitShiftLocal) * overviewScale);
            const double railSyncY = 82.0;

            var leftRailLeds = new StagePoint[]
            {
                new(leftRailX - 0.5, 55.5),
                new(leftRailX - 0.5, 61.0),
                new(leftRailX - 0.5, 66.5),
                new(leftRailX - 0.5, 72.0)
            };
            var rightRailLeds = new StagePoint[]
            {
                new(rightRailX + 0.5, 55.5),
                new(rightRailX + 0.5, 61.0),
                new(rightRailX + 0.5, 66.5),
                new(rightRailX + 0.5, 72.0)
            };

            DrawLedArray(dc, leftRailLeds, frame.LedIntensities, ledColor, radius: 1.55, squarePill: true);
            DrawLedArray(dc, rightRailLeds, frame.LedIntensities, ledColor, radius: 1.55, squarePill: true);

            double focusPulse = Math.Max(0.35, frame.PressAmount);
            DrawOverviewFocusDot(dc, new WpfPoint(leftRailX, railSyncY), accent, focusPulse);
            var rightFocus = new WpfPoint(rightRailX, railSyncY);
            DrawOverviewFocusDot(dc, rightFocus, accent, focusPulse);
            return rightFocus;
        }
        else
        {
            const double overviewTy = 6.0;
            bool isPro2 = spec.Model == PairingControllerModel.Switch2Pro;

            // Ground shadow beneath full Pro silhouette
            dc.DrawEllipse(ShadowBrush, null, new WpfPoint(80.0, 108.5), 50.0, 3.6);

            dc.PushTransform(new TranslateTransform(overviewTx, overviewTy));
            dc.PushTransform(new ScaleTransform(overviewScale, overviewScale));
            try
            {
                DrawSwitchProFront(dc, isPro2, compactCard: false, drawStaticLeds: false);
            }
            finally
            {
                dc.Pop();
                dc.Pop();
            }

            // Live synced LEDs on the real physical location (TOP rim for Pro 2, BOTTOM rim for Pro 1)
            double overviewLedRadius = isPro2 ? 1.65 : 2.05;
            DrawLedArray(dc, spec.OverviewLedPositions, frame.LedIntensities, ledColor, overviewLedRadius, squarePill: isPro2);

            // Crisp Apple-blue focus indicator marking top SYNC or top USB-C port
            var focusPt = new WpfPoint(spec.OverviewFocusPoint.X, spec.OverviewFocusPoint.Y);
            DrawOverviewFocusDot(dc, focusPt, accent, Math.Max(0.35, frame.PressAmount));
            return focusPt;
        }
    }

    private static void DrawBlueprintLeader(DrawingContext dc, PairingControllerModel model, WpfPoint focusPt)
    {
        double loupeEntryX = PairingTimelineSpec.LoupeLeft;
        var geo = new StreamGeometry();
        using (StreamGeometryContext ctx = geo.Open())
        {
            if (model == PairingControllerModel.JoyCon2)
            {
                // Route cleanly alongside the right rail clear of both split chevrons and R shoulder bumper
                double gapTrackX = Math.Max(89.5, focusPt.X - 5.2);
                ctx.BeginFigure(new WpfPoint(focusPt.X - 3.5, focusPt.Y), isFilled: false, isClosed: false);
                ctx.LineTo(new WpfPoint(gapTrackX, focusPt.Y), isStroked: true, isSmoothJoin: true);
                ctx.LineTo(new WpfPoint(gapTrackX, 11.0), isStroked: true, isSmoothJoin: true);
                ctx.LineTo(new WpfPoint(153.0, 11.0), isStroked: true, isSmoothJoin: true);
                ctx.LineTo(new WpfPoint(153.0, 44.0), isStroked: true, isSmoothJoin: true);
                ctx.LineTo(new WpfPoint(loupeEntryX, 44.0), isStroked: true, isSmoothJoin: true);
            }
            else
            {
                // Clean orthogonal architectural callout from top edge of Pro controller into the top-edge loupe
                ctx.BeginFigure(new WpfPoint(focusPt.X, focusPt.Y - 4.5), isFilled: false, isClosed: false);
                ctx.LineTo(new WpfPoint(focusPt.X, 14.5), isStroked: true, isSmoothJoin: true);
                ctx.LineTo(new WpfPoint(153.0, 14.5), isStroked: true, isSmoothJoin: true);
                ctx.LineTo(new WpfPoint(153.0, 44.0), isStroked: true, isSmoothJoin: true);
                ctx.LineTo(new WpfPoint(loupeEntryX, 44.0), isStroked: true, isSmoothJoin: true);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, LeaderDashedPen, geo);
        dc.DrawEllipse(LeaderBrush, null, new WpfPoint(loupeEntryX, 44.0), 2.1, 2.1);
    }

    private static void DrawMagnifiedLoupeZone(
        DrawingContext dc,
        PairingTimelineSpec spec,
        PairingFrameState frame,
        WpfColor accent,
        WpfColor ledColor,
        double pixelsPerDip)
    {
        var loupeRect = new Rect(
            PairingTimelineSpec.LoupeLeft,
            PairingTimelineSpec.LoupeTop,
            PairingTimelineSpec.LoupeWidth,
            PairingTimelineSpec.LoupeHeight);

        // Loupe card surface
        dc.DrawRoundedRectangle(LoupeBgBrush, null, loupeRect, 10.0, 10.0);

        // Clip all magnified hardware, finger, and cable elements cleanly inside the loupe frame
        dc.PushClip(LoupeClipGeo);
        try
        {
            // Hardware detail bar (applies subtle spring nudge on press / USB snap-in)
            dc.PushTransform(new TranslateTransform(0.0, frame.ChassisNudgeY));
            try
            {
                bool wiredUsb = spec.EffectiveMode == PairingDemoMode.WiredUsb;
                double pivotY = wiredUsb
                    ? PairingTimelineSpec.LoupeWiredPivotY
                    : PairingTimelineSpec.LoupeWirelessPivotY;

                switch (spec.Model)
                {
                    case PairingControllerModel.Switch2Pro:
                        DrawProTopObliqueLoupe(dc, isPro2: true, pivotY, frame.PressAmount, accent, wiredUsb, pixelsPerDip);
                        break;

                    case PairingControllerModel.JoyCon2:
                        DrawJoyCon2RailObliqueLoupe(dc, pivotY, frame.PressAmount, accent, pixelsPerDip);
                        break;

                    default:
                        DrawProTopObliqueLoupe(dc, isPro2: false, pivotY, frame.PressAmount, accent, wiredUsb, pixelsPerDip);
                        break;
                }

                // Enlarged 4 LEDs inside the loupe (aligned along the exact same -8 deg oblique plane)
                if (spec.LoupeLedPositions.Count > 0)
                {
                    double loupeLedRadius = spec.Model == PairingControllerModel.JoyCon2 ? 2.05 : 2.25;
                    DrawLedArray(dc, spec.LoupeLedPositions, frame.LedIntensities, ledColor, radius: loupeLedRadius, squarePill: true);
                }

                // Target focus ripple + hold progress arc
                var targetPt = new WpfPoint(spec.TargetPoint.X, spec.TargetPoint.Y);
                DrawTargetFeedback(dc, targetPt, frame.HoldProgress, frame.RippleProgress, accent, spec.Actor == PairingActorKind.UsbCCable);
            }
            finally
            {
                dc.Pop();
            }

            // Moving actor (unified monochrome finger OR oblique-aligned minimalist USB-C plug)
            if (frame.ActorOpacity > 0.01)
            {
                var actorPt = new WpfPoint(frame.ActorPosition.X, frame.ActorPosition.Y + (frame.ChassisNudgeY * 0.5));
                if (spec.Actor == PairingActorKind.UsbCCable)
                {
                    DrawMonochromeUsbCPlug(dc, actorPt, frame.ActorOpacity, spec.ActorAngleDegrees);
                }
                else
                {
                    double tilt = spec.ActorAngleDegrees - (frame.PressAmount * 2.8);
                    DrawMonochromeFinger(dc, actorPt, frame.PressAmount, frame.ActorOpacity, tilt);
                }
            }
        }
        finally
        {
            dc.Pop();
        }

        // Crisp outer loupe hairline border rendered above clipped interior
        dc.DrawRoundedRectangle(null, StageHairlinePen, loupeRect, 10.0, 10.0);
    }

    private static void DrawProTopObliqueLoupe(
        DrawingContext dc,
        bool isPro2,
        double pivotY,
        double pressAmount,
        WpfColor accent,
        bool wiredUsb,
        double pixelsPerDip)
    {
        dc.PushTransform(new TranslateTransform(PairingTimelineSpec.LoupePivotX, pivotY));
        dc.PushTransform(new RotateTransform(PairingTimelineSpec.LoupeTiltDegrees));
        try
        {
            // Layer 1: Rear ergonomic ZL / ZR triggers peeking softly behind the curved shoulder crown
            dc.DrawGeometry(BumperBrush, StageDetailPen, ProObliqueZlGeo);
            dc.DrawGeometry(BumperBrush, StageDetailPen, ProObliqueZrGeo);

            // Layer 2: Sculptural front+top shell sweeping smoothly downward to suggest full 3/4 controller volume
            dc.DrawGeometry(BodyBrush, null, ProObliqueShellGeo);
            dc.PushClip(ProObliqueShellGeo);
            try
            {
                // Top crown plane (Switch 2 Pro has signature light two-tone contrast band; Pro 1 has sleek subtle top trim)
                dc.DrawGeometry(isPro2 ? PanelBrush : LoupeBgBrush, null, ProObliqueTopCrownGeo);
                dc.DrawGeometry(null, StageMutedPen, ProObliqueBevelSeamGeo);

                // Subtle receding front-face landmarks below the ridge so 3/4 controller orientation reads instantaneously
                if (isPro2)
                {
                    dc.DrawEllipse(null, SubtleLandmarkPen, new WpfPoint(-64.0, 44.0), 17.5, 13.0);
                }
                dc.DrawEllipse(LoupeBgBrush, SubtleLandmarkPen, new WpfPoint(-64.0, 44.0), 13.8, 10.2);
                dc.DrawEllipse(BodyBrush, SubtleLandmarkPen, new WpfPoint(-64.0, 44.0), 8.2, 6.0);

                // Faint upper-front - and + pills & right face button hints receding on front face
                dc.DrawEllipse(LoupeBgBrush, SubtleLandmarkPen, new WpfPoint(-33.0, 31.0), 3.2, 2.5);
                dc.DrawEllipse(LoupeBgBrush, SubtleLandmarkPen, new WpfPoint(33.0, 31.0), 3.2, 2.5);
                dc.DrawEllipse(BodyBrush, SubtleLandmarkPen, new WpfPoint(63.0, 36.0), 5.2, 4.0);
                dc.DrawEllipse(BodyBrush, SubtleLandmarkPen, new WpfPoint(52.0, 46.0), 5.2, 4.0);
            }
            finally
            {
                dc.Pop();
            }

            // Primary curved outer silhouette contour
            dc.DrawGeometry(null, StageOutlinePen, ProObliqueShellGeo);

            if (isPro2)
            {
                // Real Switch 2 Pro top plateau: continuous light-gray cap with angled L/R wing seams
                dc.DrawGeometry(null, StageDetailPen, Pro2TopWingSeamsGeo);
                DrawCenteredLabel(dc, "L", new WpfPoint(-65.0, -5.5), 7.6, SubtleBrush, pixelsPerDip);
                DrawCenteredLabel(dc, "R", new WpfPoint(65.0, -5.5), 7.6, SubtleBrush, pixelsPerDip);

                // Rear centerline: SYNC (-25, -4) -> USB-C (0, -4) -> Charge LED (+25, -4)
                DrawSyncButtonOblique(dc, new WpfPoint(-25.0, -4.0), activePress: wiredUsb ? 0.0 : pressAmount, accent);
                DrawUsbCPortOblique(dc, new WpfPoint(0.0, -4.0), highlight: wiredUsb ? pressAmount : 0.0, accent);
                dc.DrawEllipse(InkBrush, null, new WpfPoint(25.0, -4.0), 1.65, 1.35);

                // Front edge (centered directly in front of USB-C): 4 square Player LEDs (-12, -4, +4, +12 at y=+8)
                // Recessed sockets rendered cleanly before DrawLedArray lights them green
                if (!wiredUsb)
                {
                    WpfBrush labelBrush = pressAmount > 0.25 ? new SolidColorBrush(accent) : SubtleBrush;
                    DrawCenteredLabel(dc, "SYNC", new WpfPoint(-25.0, 22.5), 7.6, labelBrush, pixelsPerDip);
                }
                else
                {
                    WpfBrush labelBrush = pressAmount > 0.25 ? new SolidColorBrush(accent) : SubtleBrush;
                    DrawCenteredLabel(dc, "USB-C", new WpfPoint(0.0, 22.5), 7.6, labelBrush, pixelsPerDip);
                }
            }
            else
            {
                // Switch Pro (Pro 1) sculpted flush L / R shoulder bumpers
                dc.DrawGeometry(BodyBrush, StageDetailPen, ProObliqueLBumperGeo);
                dc.DrawGeometry(BodyBrush, StageDetailPen, ProObliqueRBumperGeo);
                DrawCenteredLabel(dc, "L", new WpfPoint(-61.0, -8.2), 7.6, SubtleBrush, pixelsPerDip);
                DrawCenteredLabel(dc, "R", new WpfPoint(61.0, -8.2), 7.6, SubtleBrush, pixelsPerDip);

                // Switch Pro (Pro 1) top bezel strip: SYNC (-22, 0) -> USB-C (+4, 0) -> Charge pin (+24, 0)
                dc.DrawRoundedRectangle(BodyBrush, StageHairlinePen, new Rect(-34.0, -8.5, 68.0, 17.0), 5.5, 5.5);

                DrawSyncButtonOblique(dc, new WpfPoint(-22.0, 0.0), activePress: wiredUsb ? 0.0 : pressAmount, accent);
                if (!wiredUsb)
                {
                    WpfBrush labelBrush = pressAmount > 0.25 ? new SolidColorBrush(accent) : SubtleBrush;
                    DrawCenteredLabel(dc, "SYNC", new WpfPoint(-22.0, 21.5), 7.8, labelBrush, pixelsPerDip);
                }

                DrawUsbCPortOblique(dc, new WpfPoint(4.0, 0.0), highlight: wiredUsb ? pressAmount : 0.0, accent);
                if (wiredUsb)
                {
                    WpfBrush labelBrush = pressAmount > 0.25 ? new SolidColorBrush(accent) : SubtleBrush;
                    DrawCenteredLabel(dc, "USB-C", new WpfPoint(4.0, 21.5), 7.8, labelBrush, pixelsPerDip);
                }

                // Unlit charge pin dot beside USB-C (Pro 1 hardware detail)
                dc.DrawEllipse(LedOffBrush, null, new WpfPoint(24.0, 0.0), 1.6, 1.3);
            }
        }
        finally
        {
            dc.Pop();
            dc.Pop();
        }
    }

    private static void DrawJoyCon2RailObliqueLoupe(
        DrawingContext dc,
        double pivotY,
        double pressAmount,
        WpfColor accent,
        double pixelsPerDip)
    {
        // Subtle "L / R" badge tucked cleanly in upper-right corner above ZR trigger
        dc.DrawRoundedRectangle(BodyBrush, StageHairlinePen, new Rect(291.0, 14.0, 34.0, 15.0), 7.5, 7.5);
        DrawCenteredLabel(dc, "L / R", new WpfPoint(308.0, 21.5), 7.6, SubtleBrush, pixelsPerDip);

        dc.PushTransform(new TranslateTransform(PairingTimelineSpec.LoupePivotX, pivotY));
        dc.PushTransform(new RotateTransform(PairingTimelineSpec.LoupeTiltDegrees));
        try
        {
            const double islandY = -0.7;

            // Layer 1: Magnified ergonomic ZR trigger ramp sweeping behind the upper-right SR region (matches R Joy-Con 2)
            dc.DrawGeometry(BumperBrush, StageDetailPen, JoyCon2SideZrTriggerGeo);
            dc.DrawGeometry(null, StageMutedPen, JoyCon2SideZrCreaseGeo);

            // Layer 2: Centered thumbstick base collar, visible stem, and proud mushroom cap directly beneath the center connector
            dc.DrawRoundedRectangle(PanelBrush, StageThinPen, new Rect(1.8, 19.2, 12.4, 2.8), 1.2, 1.2);
            dc.DrawRectangle(BumperBrush, StageDetailPen, new Rect(4.8, 20.8, 6.4, 5.4));
            dc.DrawGeometry(PanelBrush, StageDetailPen, JoyCon2SideStickCapGeo);

            // Layer 3: Magnified monochrome Joy-Con 2 (R) side housing (cleanly cropped by loupe bounds like Pro 2 / Pro 1)
            dc.DrawRoundedRectangle(SaddleBrush, StageOutlinePen, new Rect(-108.0, -17.5, 216.0, 37.5), 16.0, 16.0);

            // Layer 4: Protruding flat magnetic rail island (bright white contrast matching real colored inner rail)
            dc.DrawRoundedRectangle(BodyBrush, StageDetailPen, new Rect(-100.0, -12.5, 200.0, 23.6), 10.5, 10.5);

            // Hint of left smooth circular mouse-glide pad framing the far left edge
            dc.DrawEllipse(PanelBrush, StageThinPen, new WpfPoint(-80.0, islandY), 7.6, 7.6);

            // Large flush inlaid SL button (left of SYNC)
            dc.DrawRoundedRectangle(PanelBrush, StageDetailPen, new Rect(-68.0, islandY - 7.5, 38.0, 15.0), 4.0, 4.0);
            DrawCenteredLabel(dc, "SL", new WpfPoint(-49.0, islandY), 8.0, SubtleBrush, pixelsPerDip);

            // Recessed circular SYNC button (between SL and center magnetic connector, matching real R Joy-Con 2)
            DrawSyncButtonSideFlat(dc, new WpfPoint(-18.0, islandY), activePress: pressAmount, accent);

            // Central dark recessed magnetic connector slot with internal contact pin bar (centered above thumbstick)
            dc.DrawRoundedRectangle(InkBrush, null, new Rect(-6.5, islandY - 4.0, 29.0, 8.0), 1.6, 1.6);
            dc.DrawLine(StageThinPen, new WpfPoint(-3.3, islandY - 1.2), new WpfPoint(19.3, islandY - 1.2));

            // Compact dark rounded-square optical mouse sensor window (between connector and SR)
            dc.DrawRoundedRectangle(InkBrush, null, new Rect(28.0, islandY - 5.3, 9.4, 10.6), 2.5, 2.5);
            dc.DrawEllipse(SubtleSoftBrush, null, new WpfPoint(32.7, islandY), 2.15, 2.15);

            // Large flush inlaid SR button (cleanly framed on right)
            dc.DrawRoundedRectangle(PanelBrush, StageDetailPen, new Rect(43.0, islandY - 7.5, 38.0, 15.0), 4.0, 4.0);
            DrawCenteredLabel(dc, "SR", new WpfPoint(60.5, islandY), 8.0, SubtleBrush, pixelsPerDip);

            // Crisp SYNC callout label cleanly beneath SYNC button, well clear of centered thumbstick cap
            WpfBrush syncLabelBrush = pressAmount > 0.25 ? new SolidColorBrush(accent) : SubtleBrush;
            DrawCenteredLabel(dc, "SYNC", new WpfPoint(-20.0, 29.0), 7.8, syncLabelBrush, pixelsPerDip);
        }
        finally
        {
            dc.Pop();
            dc.Pop();
        }
    }

    private static void DrawSyncButtonSideFlat(DrawingContext dc, WpfPoint center, double activePress, WpfColor accent)
    {
        dc.DrawEllipse(SaddleBrush, StageThinPen, center, 6.4, 6.4);

        double btnShift = activePress * 0.85;
        WpfBrush btnFill = activePress > 0.05
            ? new SolidColorBrush(BlendColor(BodyFillColor, WpfColor.FromRgb(0xEA, 0xF3, 0xFF), activePress))
            : BodyBrush;
        WpfPen btnPen = activePress > 0.05
            ? new WpfPen(new SolidColorBrush(BlendColor(InkColor, accent, activePress)), 1.45)
            : StageDetailPen;
        dc.DrawEllipse(btnFill, btnPen, new WpfPoint(center.X, center.Y + btnShift), 4.1, 4.1);
    }

    private static void DrawSyncButtonOblique(DrawingContext dc, WpfPoint center, double activePress, WpfColor accent)
    {
        // Subtle 3/4 perspective foreshortening (rx > ry) so circular button sits natively on the angled plane
        dc.DrawEllipse(SaddleBrush, StageThinPen, center, 5.8, 4.6);

        double btnShift = activePress * 0.85;
        WpfBrush btnFill = activePress > 0.05
            ? new SolidColorBrush(BlendColor(BodyFillColor, WpfColor.FromRgb(0xEA, 0xF3, 0xFF), activePress))
            : BodyBrush;
        WpfPen btnPen = activePress > 0.05
            ? new WpfPen(new SolidColorBrush(BlendColor(InkColor, accent, activePress)), 1.45)
            : StageDetailPen;
        dc.DrawEllipse(btnFill, btnPen, new WpfPoint(center.X, center.Y + btnShift), 3.7, 2.95);
    }

    private static void DrawUsbCPortOblique(DrawingContext dc, WpfPoint center, double highlight, WpfColor accent)
    {
        WpfPen usbPen = highlight > 0.15
            ? new WpfPen(new SolidColorBrush(BlendColor(InkColor, accent, highlight)), 1.35)
            : StageDetailPen;
        dc.DrawRoundedRectangle(BumperBrush, usbPen, new Rect(center.X - 7.8, center.Y - 2.9, 15.6, 5.8), 2.9, 2.9);
        dc.DrawLine(StageThinPen, new WpfPoint(center.X - 3.6, center.Y), new WpfPoint(center.X + 3.6, center.Y));
    }

    private static void DrawOverviewFocusDot(DrawingContext dc, WpfPoint center, WpfColor accent, double strength)
    {
        byte haloAlpha = (byte)Math.Round(55.0 + (45.0 * strength));
        var haloBrush = new SolidColorBrush(WpfColor.FromArgb(haloAlpha, accent.R, accent.G, accent.B));
        dc.DrawEllipse(haloBrush, null, center, 5.4, 5.4);
        var coreBrush = new SolidColorBrush(accent);
        dc.DrawEllipse(coreBrush, null, center, 2.5, 2.5);
    }

    private static void DrawSplitChevron(DrawingContext dc, WpfPoint center, bool pointLeft)
    {
        double dir = pointLeft ? -1.0 : 1.0;
        dc.DrawLine(SplitArrowPen, new WpfPoint(center.X - (dir * 2.5), center.Y - 3.2), new WpfPoint(center.X + (dir * 1.5), center.Y));
        dc.DrawLine(SplitArrowPen, new WpfPoint(center.X + (dir * 1.5), center.Y), new WpfPoint(center.X - (dir * 2.5), center.Y + 3.2));
    }

    private static void DrawSwitchProFront(DrawingContext dc, bool isPro2, bool compactCard, bool drawStaticLeds)
    {
        WpfPen outlinePen = compactCard ? CardOutlinePen : OverviewOutlinePen;
        WpfPen bumperPen = compactCard ? CardBumperPen : OverviewBumperPen;
        WpfPen detailPen = compactCard ? CardDetailPen : OverviewDetailPen;
        WpfPen subtlePen = compactCard ? CardSubtlePen : OverviewSubtlePen;

        // Flush L / R shoulder brows (Pro 2 has brighter contrasting light-gray shoulder wings)
        dc.DrawGeometry(isPro2 ? BodyBrush : BumperBrush, bumperPen, SwitchProLeftBumperGeo);
        dc.DrawGeometry(isPro2 ? BodyBrush : BumperBrush, bumperPen, SwitchProRightBumperGeo);

        // Main chassis fill
        dc.DrawGeometry(BodyBrush, null, SwitchProOuterGeo);

        // Surface differentiation clipped cleanly to outer silhouette:
        // - Switch 2 Pro: wide U-shaped faceplate seam running cleanly outside controls & connecting across bottom, with soft wraparound grip tone
        // - Switch Pro (Pro 1): classic diagonal modular grip panels with seam lines
        dc.PushClip(SwitchProOuterGeo);
        try
        {
            if (isPro2)
            {
                dc.DrawGeometry(PanelBrush, null, Pro2WraparoundGripGeo);
                dc.DrawGeometry(null, subtlePen, Pro2FaceplateContourGeo);
            }
            else
            {
                dc.DrawGeometry(SaddleBrush, null, SwitchProLeftGripGeo);
                dc.DrawGeometry(SaddleBrush, null, SwitchProRightGripGeo);
                dc.DrawLine(subtlePen, new WpfPoint(41, 63), new WpfPoint(88, 103));
                dc.DrawLine(subtlePen, new WpfPoint(199, 63), new WpfPoint(152, 103));
            }
        }
        finally
        {
            dc.Pop();
        }

        // Primary structural outline
        dc.DrawGeometry(null, outlinePen, SwitchProOuterGeo);

        // Center cluster rendered consistently on both Pro 2 and Pro 1 cards & overview:
        // Upper: - and + | Mid: Capture (square) and Home (circle) | Pro 2 adds C button at bottom center (between D-pad & right stick)
        double rSmall = compactCard ? 3.1 : 3.4;
        dc.DrawEllipse(PanelBrush, detailPen, new WpfPoint(96.5, 43.0), rSmall, rSmall);
        dc.DrawEllipse(PanelBrush, detailPen, new WpfPoint(143.5, 43.0), rSmall, rSmall);

        if (!compactCard)
        {
            dc.DrawLine(detailPen, new WpfPoint(94.8, 43.0), new WpfPoint(98.2, 43.0));
            dc.DrawLine(detailPen, new WpfPoint(141.8, 43.0), new WpfPoint(145.2, 43.0));
            dc.DrawLine(detailPen, new WpfPoint(143.5, 41.3), new WpfPoint(143.5, 44.7));
        }

        dc.DrawRoundedRectangle(PanelBrush, detailPen, new Rect(101.5, 54.0, 6.6, 6.6), 1.5, 1.5);
        dc.DrawEllipse(PanelBrush, detailPen, new WpfPoint(135.2, 57.3), 4.1, 4.1);

        if (isPro2)
        {
            // Real Switch 2 Pro C button: rounded square nestled cleanly above the continuous bottom faceplate seam
            dc.DrawRoundedRectangle(PanelBrush, detailPen, new Rect(116.4, 79.8, 7.2, 6.4), 1.6, 1.6);
        }

        // Upper-left asymmetrical thumbstick (Pro 2 features light anti-friction glide collar ring)
        if (isPro2)
        {
            dc.DrawEllipse(BodyBrush, subtlePen, new WpfPoint(69.5, 53.0), 13.6, 13.6);
        }
        dc.DrawEllipse(PanelBrush, detailPen, new WpfPoint(69.5, 53.0), 11.8, 11.8);
        dc.DrawEllipse(BodyBrush, subtlePen, new WpfPoint(69.5, 53.0), 7.6, 7.6);

        // Classic raised Plus (+) D-pad
        dc.DrawGeometry(PanelBrush, detailPen, SwitchProDpadGeo);
        if (!compactCard)
        {
            dc.DrawEllipse(SubtleSoftBrush, null, new WpfPoint(92.0, 78.0), 2.0, 2.0);
        }

        // Lower-right asymmetrical thumbstick (Pro 2 features light anti-friction glide collar ring)
        double rightStickY = isPro2 ? 77.0 : 79.0;
        if (isPro2)
        {
            dc.DrawEllipse(BodyBrush, subtlePen, new WpfPoint(144.0, rightStickY), 13.4, 13.4);
        }
        dc.DrawEllipse(PanelBrush, detailPen, new WpfPoint(144.0, rightStickY), 11.8, 11.8);
        dc.DrawEllipse(BodyBrush, subtlePen, new WpfPoint(144.0, rightStickY), 7.6, 7.6);

        // Upper-right 4 ABXY face buttons
        dc.DrawEllipse(BodyBrush, detailPen, new WpfPoint(170.5, 41.5), 4.9, 4.9);
        dc.DrawEllipse(BodyBrush, detailPen, new WpfPoint(170.5, 65.5), 4.9, 4.9);
        dc.DrawEllipse(BodyBrush, detailPen, new WpfPoint(158.5, 53.5), 4.9, 4.9);
        dc.DrawEllipse(BodyBrush, detailPen, new WpfPoint(182.5, 53.5), 4.9, 4.9);

        // Static LED hints for card thumbnails:
        // - Switch 2 Pro: 4 centered top-rim LEDs (located on the front edge of the top plateau)
        // - Switch Pro (Pro 1): 4 centered bottom-rim LEDs
        if (drawStaticLeds)
        {
            double dotR = compactCard ? 1.65 : 1.4;
            if (!isPro2)
            {
                dc.DrawEllipse(SubtleBrush, null, new WpfPoint(111.0, 89.5), dotR, dotR);
                dc.DrawEllipse(SubtleSoftBrush, null, new WpfPoint(117.0, 89.5), dotR, dotR);
                dc.DrawEllipse(SubtleSoftBrush, null, new WpfPoint(123.0, 89.5), dotR, dotR);
                dc.DrawEllipse(SubtleSoftBrush, null, new WpfPoint(129.0, 89.5), dotR, dotR);
            }
            else
            {
                dc.DrawEllipse(SubtleBrush, null, new WpfPoint(111.0, 30.8), dotR, dotR);
                dc.DrawEllipse(SubtleSoftBrush, null, new WpfPoint(117.0, 30.8), dotR, dotR);
                dc.DrawEllipse(SubtleSoftBrush, null, new WpfPoint(123.0, 30.8), dotR, dotR);
                dc.DrawEllipse(SubtleSoftBrush, null, new WpfPoint(129.0, 30.8), dotR, dotR);
            }
        }
    }

    private static void DrawJoyCon2CardPair(
        DrawingContext dc,
        bool compactCard,
        double splitShiftPx,
        bool leftActive = true,
        bool rightActive = true)
    {
        WpfPen activeOutlinePen = compactCard ? CardOutlinePen : OverviewOutlinePen;
        WpfPen activeBumperPen = compactCard ? CardBumperPen : OverviewBumperPen;
        WpfPen activeDetailPen = compactCard ? CardDetailPen : OverviewDetailPen;
        WpfPen activeSubtlePen = compactCard ? CardSubtlePen : OverviewSubtlePen;

        // Left Joy-Con 2 (shifts outward -splitShiftPx when splitting apart)
        WpfPen leftOutlinePen = leftActive || !compactCard ? activeOutlinePen : CardInactiveOutlinePen;
        WpfPen leftBumperPen = leftActive || !compactCard ? activeBumperPen : CardInactiveBumperPen;
        WpfPen leftDetailPen = leftActive || !compactCard ? activeDetailPen : CardInactiveDetailPen;
        WpfPen leftSubtlePen = leftActive || !compactCard ? activeSubtlePen : CardInactiveSubtlePen;
        WpfBrush leftBodyBrush = leftActive || !compactCard ? BodyBrush : InactiveBodyBrush;
        WpfBrush leftPanelBrush = leftActive || !compactCard ? PanelBrush : InactivePanelBrush;
        WpfBrush leftSaddleBrush = leftActive || !compactCard ? SaddleBrush : InactivePanelBrush;
        WpfBrush leftBumperBrush = leftActive || !compactCard ? BumperBrush : InactiveBumperBrush;

        dc.PushTransform(new TranslateTransform(-splitShiftPx, 0.0));
        try
        {
            dc.DrawGeometry(leftBumperBrush, leftBumperPen, JoyCon2LeftBumperGeo);
            dc.DrawGeometry(leftBodyBrush, null, JoyCon2LeftBodyGeo);
            dc.PushClip(JoyCon2LeftBodyGeo);
            try
            {
                dc.DrawRectangle(leftSaddleBrush, null, new Rect(101.0, 22.0, 8.0, 116.0));
                dc.DrawLine(leftSubtlePen, new WpfPoint(101.0, 24.0), new WpfPoint(101.0, 136.0));
            }
            finally
            {
                dc.Pop();
            }
            dc.DrawGeometry(null, leftOutlinePen, JoyCon2LeftBodyGeo);

            dc.DrawLine(leftDetailPen, new WpfPoint(89.0, 34.0), new WpfPoint(96.5, 34.0));
            dc.DrawEllipse(leftPanelBrush, leftDetailPen, new WpfPoint(80.0, 58.0), 12.2, 12.2);
            dc.DrawEllipse(leftBodyBrush, leftSubtlePen, new WpfPoint(80.0, 58.0), 7.6, 7.6);

            dc.DrawEllipse(leftBodyBrush, leftDetailPen, new WpfPoint(80.0, 84.5), 4.3, 4.3);
            dc.DrawEllipse(leftBodyBrush, leftDetailPen, new WpfPoint(80.0, 105.5), 4.3, 4.3);
            dc.DrawEllipse(leftBodyBrush, leftDetailPen, new WpfPoint(69.5, 95.0), 4.3, 4.3);
            dc.DrawEllipse(leftBodyBrush, leftDetailPen, new WpfPoint(90.5, 95.0), 4.3, 4.3);
            dc.DrawRoundedRectangle(leftPanelBrush, leftDetailPen, new Rect(86.0, 117.0, 8.0, 8.0), 1.8, 1.8);
        }
        finally
        {
            dc.Pop();
        }

        // Right Joy-Con 2 (shifts outward +splitShiftPx when splitting apart)
        WpfPen rightOutlinePen = rightActive || !compactCard ? activeOutlinePen : CardInactiveOutlinePen;
        WpfPen rightBumperPen = rightActive || !compactCard ? activeBumperPen : CardInactiveBumperPen;
        WpfPen rightDetailPen = rightActive || !compactCard ? activeDetailPen : CardInactiveDetailPen;
        WpfPen rightSubtlePen = rightActive || !compactCard ? activeSubtlePen : CardInactiveSubtlePen;
        WpfBrush rightBodyBrush = rightActive || !compactCard ? BodyBrush : InactiveBodyBrush;
        WpfBrush rightPanelBrush = rightActive || !compactCard ? PanelBrush : InactivePanelBrush;
        WpfBrush rightSaddleBrush = rightActive || !compactCard ? SaddleBrush : InactivePanelBrush;
        WpfBrush rightBumperBrush = rightActive || !compactCard ? BumperBrush : InactiveBumperBrush;

        dc.PushTransform(new TranslateTransform(splitShiftPx, 0.0));
        try
        {
            dc.DrawGeometry(rightBumperBrush, rightBumperPen, JoyCon2RightBumperGeo);
            dc.DrawGeometry(rightBodyBrush, null, JoyCon2RightBodyGeo);
            dc.PushClip(JoyCon2RightBodyGeo);
            try
            {
                dc.DrawRectangle(rightSaddleBrush, null, new Rect(131.0, 22.0, 8.0, 116.0));
                dc.DrawLine(rightSubtlePen, new WpfPoint(139.0, 24.0), new WpfPoint(139.0, 136.0));
            }
            finally
            {
                dc.Pop();
            }
            dc.DrawGeometry(null, rightOutlinePen, JoyCon2RightBodyGeo);

            dc.DrawLine(rightDetailPen, new WpfPoint(143.5, 34.0), new WpfPoint(151.0, 34.0));
            dc.DrawLine(rightDetailPen, new WpfPoint(147.25, 30.25), new WpfPoint(147.25, 37.75));

            dc.DrawEllipse(rightBodyBrush, rightDetailPen, new WpfPoint(160.0, 45.5), 4.3, 4.3);
            dc.DrawEllipse(rightBodyBrush, rightDetailPen, new WpfPoint(160.0, 66.5), 4.3, 4.3);
            dc.DrawEllipse(rightBodyBrush, rightDetailPen, new WpfPoint(149.5, 56.0), 4.3, 4.3);
            dc.DrawEllipse(rightBodyBrush, rightDetailPen, new WpfPoint(170.5, 56.0), 4.3, 4.3);

            dc.DrawEllipse(rightPanelBrush, rightDetailPen, new WpfPoint(160.0, 91.5), 12.2, 12.2);
            dc.DrawEllipse(rightBodyBrush, rightSubtlePen, new WpfPoint(160.0, 91.5), 7.6, 7.6);

            dc.DrawEllipse(rightPanelBrush, rightDetailPen, new WpfPoint(150.0, 114.5), 4.2, 4.2);
            dc.DrawRoundedRectangle(rightPanelBrush, rightDetailPen, new Rect(146.2, 123.0, 7.6, 6.2), 1.8, 1.8);
        }
        finally
        {
            dc.Pop();
        }
    }

    private static void DrawLedArray(
        DrawingContext dc,
        IReadOnlyList<StagePoint> positions,
        double[] intensities,
        WpfColor ledColor,
        double radius,
        bool squarePill)
    {
        for (int i = 0; i < positions.Count; i++)
        {
            double intensity = i < intensities.Length ? Math.Clamp(intensities[i], 0.0, 1.0) : 0.0;
            var center = new WpfPoint(positions[i].X, positions[i].Y);

            if (intensity > 0.02)
            {
                var outerGlow = new RadialGradientBrush
                {
                    GradientOrigin = new WpfPoint(0.5, 0.5),
                    Center = new WpfPoint(0.5, 0.5),
                    RadiusX = 0.5,
                    RadiusY = 0.5
                };
                outerGlow.GradientStops.Add(new GradientStop(
                    WpfColor.FromArgb((byte)Math.Round(115.0 * intensity), ledColor.R, ledColor.G, ledColor.B), 0.0));
                outerGlow.GradientStops.Add(new GradientStop(
                    WpfColor.FromArgb((byte)Math.Round(40.0 * intensity), ledColor.R, ledColor.G, ledColor.B), 0.55));
                outerGlow.GradientStops.Add(new GradientStop(
                    WpfColor.FromArgb(0, ledColor.R, ledColor.G, ledColor.B), 1.0));
                dc.DrawEllipse(outerGlow, null, center, radius * 4.5, radius * 4.5);

                WpfColor coreColor = BlendColor(
                    ledColor,
                    WpfColor.FromRgb(0xB8, 0xFA, 0xC8),
                    Math.Max(0.0, (intensity - 0.55) / 0.45) * 0.48);
                WpfColor blended = BlendColor(LedOffColor, coreColor, Math.Min(1.0, 0.28 + (intensity * 0.72)));
                DrawLedDiode(dc, center, radius, squarePill, new SolidColorBrush(blended));
            }
            else
            {
                DrawLedDiode(dc, center, radius, squarePill, LedOffBrush);
            }
        }
    }

    private static void DrawLedDiode(
        DrawingContext dc,
        WpfPoint center,
        double radius,
        bool squarePill,
        WpfBrush fill)
    {
        if (squarePill)
        {
            double size = radius * 2.0;
            dc.DrawRoundedRectangle(
                fill,
                null,
                new Rect(center.X - radius, center.Y - radius, size, size),
                1.35,
                1.35);
        }
        else
        {
            dc.DrawEllipse(fill, null, center, radius, radius);
        }
    }

    private static void DrawTargetFeedback(
        DrawingContext dc,
        WpfPoint center,
        double holdProgress,
        double rippleProgress,
        WpfColor accent,
        bool isUsbPort)
    {
        if (rippleProgress >= 0.0 && rippleProgress <= 1.0)
        {
            double minR = isUsbPort ? 6.0 : 6.6;
            double maxR = isUsbPort ? 21.0 : 20.0;
            double r = minR + ((maxR - minR) * rippleProgress);
            byte alpha = (byte)Math.Round((1.0 - rippleProgress) * 140.0);
            if (alpha > 2)
            {
                var ripplePen = new WpfPen(
                    new SolidColorBrush(WpfColor.FromArgb(alpha, accent.R, accent.G, accent.B)),
                    1.55 * (1.0 - (rippleProgress * 0.35)));
                dc.DrawEllipse(null, ripplePen, center, r, r);
            }
        }

        if (holdProgress > 0.01)
        {
            double arcRadius = 10.2;
            var trackPen = new WpfPen(
                new SolidColorBrush(WpfColor.FromArgb(46, accent.R, accent.G, accent.B)),
                1.65);
            dc.DrawEllipse(null, trackPen, center, arcRadius, arcRadius);

            double sweepDeg = Math.Clamp(holdProgress, 0.0, 0.999) * 360.0;
            if (sweepDeg >= 2.0)
            {
                var arcGeo = BuildArcGeometry(center, arcRadius, -90.0, sweepDeg);
                var arcPen = new WpfPen(
                    new SolidColorBrush(WpfColor.FromArgb(225, accent.R, accent.G, accent.B)),
                    1.85)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                dc.DrawGeometry(null, arcPen, arcGeo);
            }
        }
    }

    private static void DrawMonochromeFinger(
        DrawingContext dc,
        WpfPoint tipPosition,
        double pressAmount,
        double opacity,
        double angleDegrees)
    {
        dc.PushOpacity(opacity);
        dc.PushTransform(new TranslateTransform(tipPosition.X, tipPosition.Y));
        dc.PushTransform(new RotateTransform(angleDegrees));
        dc.PushOpacityMask(FingerAlphaMask);
        try
        {
            double shadowOffset = 2.4 - (pressAmount * 1.3);
            dc.PushTransform(new TranslateTransform(shadowOffset * 0.7, shadowOffset));
            dc.DrawGeometry(FingerShadowBrush, null, FingerBodyGeo);
            dc.Pop();

            dc.DrawGeometry(BodyBrush, FingerStrokePen, FingerBodyGeo);
            dc.DrawGeometry(PanelBrush, FingerNailPen, FingerNailGeo);
            dc.DrawGeometry(null, FingerCreasePen, FingerFoldLinesGeo);
        }
        finally
        {
            dc.Pop();
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
    }

    private static void DrawMonochromeUsbCPlug(
        DrawingContext dc,
        WpfPoint tipPosition,
        double opacity,
        double angleDegrees)
    {
        dc.PushOpacity(opacity);
        dc.PushTransform(new TranslateTransform(tipPosition.X, tipPosition.Y));
        dc.PushTransform(new RotateTransform(angleDegrees));
        dc.PushOpacityMask(CableAlphaMask);
        try
        {
            dc.DrawRectangle(BodyBrush, StageDetailPen, new Rect(-2.0, -64.0, 4.0, 31.0));
            dc.DrawRoundedRectangle(PanelBrush, StageDetailPen, new Rect(-3.8, -34.5, 7.6, 8.5), 2.0, 2.0);
            dc.DrawLine(StageMutedPen, new WpfPoint(-2.2, -31.3), new WpfPoint(2.2, -31.3));
            dc.DrawLine(StageMutedPen, new WpfPoint(-2.2, -28.7), new WpfPoint(2.2, -28.7));

            dc.DrawRoundedRectangle(BodyBrush, StageOutlinePen, new Rect(-6.8, -26.2, 13.6, 18.8), 3.0, 3.0);
            dc.DrawLine(StageMutedPen, new WpfPoint(-3.5, -18.8), new WpfPoint(3.5, -18.8));
            dc.DrawLine(StageMutedPen, new WpfPoint(-3.5, -15.5), new WpfPoint(3.5, -15.5));

            dc.DrawRoundedRectangle(BumperBrush, StageDetailPen, new Rect(-4.4, -7.6, 8.8, 7.6), 1.5, 1.5);
            dc.DrawLine(StageThinPen, new WpfPoint(0.0, -5.6), new WpfPoint(0.0, -2.0));
        }
        finally
        {
            dc.Pop();
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
    }

    private static void DrawCenteredLabel(
        DrawingContext dc,
        string text,
        WpfPoint center,
        double fontSize,
        WpfBrush brush,
        double pixelsPerDip)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.InvariantCulture,
            WpfFlowDirection.LeftToRight,
            MicroLabelTypeface,
            fontSize,
            brush,
            Math.Max(1.0, pixelsPerDip));
        dc.DrawText(formatted, new WpfPoint(center.X - (formatted.Width * 0.5), center.Y - (formatted.Height * 0.5)));
    }

    private static StreamGeometry BuildArcGeometry(WpfPoint center, double radius, double startDeg, double sweepDeg)
    {
        double startRad = startDeg * Math.PI / 180.0;
        double endRad = (startDeg + sweepDeg) * Math.PI / 180.0;

        var startPt = new WpfPoint(center.X + (radius * Math.Cos(startRad)), center.Y + (radius * Math.Sin(startRad)));
        var endPt = new WpfPoint(center.X + (radius * Math.Cos(endRad)), center.Y + (radius * Math.Sin(endRad)));

        var geo = new StreamGeometry();
        using (StreamGeometryContext ctx = geo.Open())
        {
            ctx.BeginFigure(startPt, isFilled: false, isClosed: false);
            ctx.ArcTo(
                endPt,
                new System.Windows.Size(radius, radius),
                0.0,
                isLargeArc: sweepDeg > 180.0,
                SweepDirection.Clockwise,
                isStroked: true,
                isSmoothJoin: false);
        }
        geo.Freeze();
        return geo;
    }

    private static WpfColor ToWpfColor(RgbColor c) => WpfColor.FromRgb(c.R, c.G, c.B);

    private static WpfColor BlendColor(WpfColor a, WpfColor b, double t)
    {
        double c = Math.Clamp(t, 0.0, 1.0);
        return WpfColor.FromRgb(
            (byte)Math.Round(a.R + ((b.R - a.R) * c)),
            (byte)Math.Round(a.G + ((b.G - a.G) * c)),
            (byte)Math.Round(a.B + ((b.B - a.B) * c)));
    }

    private static SolidColorBrush FreezeBrush(WpfColor color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static WpfPen FreezePen(WpfBrush brush, double thickness)
    {
        var pen = new WpfPen(brush, thickness)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        return pen;
    }

    private static WpfPen FreezeDashedPen(WpfBrush brush, double thickness, double[] dashes)
    {
        var pen = new WpfPen(brush, thickness)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            DashStyle = new DashStyle(dashes, 0.0)
        };
        pen.Freeze();
        return pen;
    }

    private static Geometry FreezeGeo(string pathData)
    {
        Geometry geo = Geometry.Parse(pathData);
        geo.Freeze();
        return geo;
    }

    private static Geometry FreezeRectGeo(Rect rect, double radius)
    {
        var geo = new RectangleGeometry(rect, radius, radius);
        geo.Freeze();
        return geo;
    }

    private static LinearGradientBrush FreezeLinearMask(double transparentAt, double opaqueAt)
    {
        var mask = new LinearGradientBrush
        {
            StartPoint = new WpfPoint(0.5, 0.0),
            EndPoint = new WpfPoint(0.5, 1.0)
        };
        mask.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0x00, 0xFF, 0xFF, 0xFF), transparentAt));
        mask.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), opaqueAt));
        mask.GradientStops.Add(new GradientStop(WpfColor.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 1.0));
        mask.Freeze();
        return mask;
    }
}
