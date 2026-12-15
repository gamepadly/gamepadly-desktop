using Gamepadly.Desktop.Core.PairingGuide;
using Xunit;

namespace Gamepadly.Desktop.Core.Tests;

public sealed class PairingAnimationTests
{
    [Theory]
    [InlineData(PairingControllerModel.Switch2Pro, PairingDemoMode.Wireless, PairingActorKind.Finger, LedChasePattern.BackAndForth, 4, 4)]
    [InlineData(PairingControllerModel.Switch2Pro, PairingDemoMode.WiredUsb, PairingActorKind.UsbCCable, LedChasePattern.SolidFirst, 4, 4)]
    [InlineData(PairingControllerModel.JoyCon2, PairingDemoMode.Wireless, PairingActorKind.Finger, LedChasePattern.BackAndForth, 4, 8)]
    [InlineData(PairingControllerModel.JoyCon2, PairingDemoMode.WiredUsb, PairingActorKind.Finger, LedChasePattern.BackAndForth, 4, 8)]
    [InlineData(PairingControllerModel.Switch1Pro, PairingDemoMode.Wireless, PairingActorKind.Finger, LedChasePattern.BackAndForth, 0, 4)]
    [InlineData(PairingControllerModel.Switch1Pro, PairingDemoMode.WiredUsb, PairingActorKind.UsbCCable, LedChasePattern.SolidFirst, 0, 4)]
    public void Catalog_SpecsHaveUnifiedLoupeAndOverviewBounds(
        PairingControllerModel model,
        PairingDemoMode mode,
        PairingActorKind expectedActor,
        LedChasePattern expectedPattern,
        int expectedLoupeLeds,
        int expectedOverviewLeds)
    {
        PairingTimelineSpec spec = PairingAnimationCatalog.GetSpec(model, mode);

        Assert.Equal(model, spec.Model);
        Assert.Equal(expectedActor, spec.Actor);
        Assert.Equal(expectedPattern, spec.LedPattern);
        Assert.Equal(expectedLoupeLeds, spec.LoupeLedPositions.Count);
        Assert.Equal(expectedOverviewLeds, spec.OverviewLedPositions.Count);

        // Target sits cleanly inside the unified right-hand detail loupe
        Assert.InRange(spec.TargetPoint.X, PairingTimelineSpec.LoupeLeft + 10.0, PairingTimelineSpec.LoupeLeft + PairingTimelineSpec.LoupeWidth - 10.0);
        Assert.InRange(spec.TargetPoint.Y, PairingTimelineSpec.LoupeTop + 10.0, PairingTimelineSpec.LoupeTop + PairingTimelineSpec.LoupeHeight - 10.0);

        // Overview focus anchor sits inside the left full-body context zone
        Assert.InRange(spec.OverviewFocusPoint.X, 12.0, 148.0);
        Assert.InRange(spec.OverviewFocusPoint.Y, 10.0, PairingTimelineSpec.StageHeight - 10.0);

        foreach (StagePoint led in spec.LoupeLedPositions)
        {
            Assert.InRange(led.X, PairingTimelineSpec.LoupeLeft + 8.0, PairingTimelineSpec.LoupeLeft + PairingTimelineSpec.LoupeWidth - 8.0);
            Assert.InRange(led.Y, PairingTimelineSpec.LoupeTop + 8.0, PairingTimelineSpec.LoupeTop + PairingTimelineSpec.LoupeHeight - 8.0);
        }

        foreach (StagePoint led in spec.OverviewLedPositions)
        {
            Assert.InRange(led.X, 12.0, 148.0);
            Assert.InRange(led.Y, 10.0, PairingTimelineSpec.StageHeight - 10.0);
        }

        Assert.True(spec.ApproachStart < spec.ApproachEnd);
        Assert.True(spec.ApproachEnd <= spec.PressStart);
        Assert.True(spec.PressStart < spec.PressEnd);
        Assert.True(spec.PressEnd <= spec.HoldStart);
        Assert.True(spec.HoldStart < spec.HoldEnd);
        Assert.True(spec.HoldEnd <= spec.ReleaseStart);
        Assert.True(spec.ReleaseStart < spec.ReleaseEnd);
        Assert.True(spec.ReleaseEnd < spec.CycleSeconds);
    }

    [Fact]
    public void JoyCon2_SplitsOutwardBeforeHoldAndResetsCleanlyAtCycleEnd()
    {
        PairingTimelineSpec spec = PairingAnimationCatalog.GetSpec(PairingControllerModel.JoyCon2, PairingDemoMode.Wireless);
        Assert.True(spec.SupportsSplitHalves);

        PairingFrameState start = PairingAnimationCatalog.Evaluate(spec, 0.0);
        Assert.Equal(0.0, start.SplitProgress, 4);

        PairingFrameState midSplit = PairingAnimationCatalog.Evaluate(spec, 0.35);
        Assert.InRange(midSplit.SplitProgress, 0.15, 0.95);

        PairingFrameState holding = PairingAnimationCatalog.Evaluate(spec, 2.20);
        Assert.Equal(1.0, holding.SplitProgress, 4);
        Assert.Equal(1.0, holding.PressAmount, 4);
        Assert.True(holding.LedIntensities.Max() > 0.7);

        PairingFrameState tail = PairingAnimationCatalog.Evaluate(spec, spec.CycleSeconds - 0.02);
        Assert.Equal(0.0, tail.SplitProgress, 4);
    }

    [Fact]
    public void WirelessPairing_PressHoldTriggersHoldArcRippleAndChasingGreenLeds()
    {
        PairingTimelineSpec spec = PairingAnimationCatalog.GetSpec(PairingControllerModel.Switch2Pro, PairingDemoMode.Wireless);

        PairingFrameState idle = PairingAnimationCatalog.Evaluate(spec, 0.0);
        Assert.Equal(0.0, idle.ActorOpacity, 4);
        Assert.Equal(0.0, idle.PressAmount, 4);
        Assert.All(idle.LedIntensities, v => Assert.Equal(0.0, v, 4));

        PairingFrameState midHold = PairingAnimationCatalog.Evaluate(spec, 1.85);
        Assert.Equal(1.0, midHold.ActorOpacity, 4);
        Assert.Equal(1.0, midHold.PressAmount, 4);
        Assert.InRange(midHold.HoldProgress, 0.25, 0.95);
        Assert.True(midHold.LedIntensities.Max() > 0.7);

        PairingFrameState laterHold = PairingAnimationCatalog.Evaluate(spec, 1.85 + spec.LedStepSeconds * 2.0);
        int peak1 = Array.IndexOf(midHold.LedIntensities, midHold.LedIntensities.Max());
        int peak2 = Array.IndexOf(laterHold.LedIntensities, laterHold.LedIntensities.Max());
        Assert.NotEqual(peak1, peak2);

        PairingFrameState tail = PairingAnimationCatalog.Evaluate(spec, spec.CycleSeconds - 0.02);
        Assert.Equal(0.0, tail.ActorOpacity, 4);
        Assert.All(tail.LedIntensities, v => Assert.Equal(0.0, v, 4));
    }

    [Fact]
    public void WiredUsb_SeatsPlugAndLightsFirstLedSteadily()
    {
        PairingTimelineSpec spec = PairingAnimationCatalog.GetSpec(PairingControllerModel.Switch1Pro, PairingDemoMode.WiredUsb);

        PairingFrameState seated = PairingAnimationCatalog.Evaluate(spec, 1.65);
        Assert.Equal(1.0, seated.ActorOpacity, 4);
        Assert.Equal(1.0, seated.PressAmount, 4);
        Assert.Equal(0.0, seated.HoldProgress, 4);
        Assert.True(seated.LedIntensities[0] > 0.7);
        Assert.Equal(0.0, seated.LedIntensities[1], 4);
        Assert.Equal(0.0, seated.LedIntensities[2], 4);
        Assert.Equal(0.0, seated.LedIntensities[3], 4);
    }

    [Fact]
    public void Evaluate_LoopsSeamlesslyAcrossCycleBoundariesAndNegativeInputs()
    {
        PairingTimelineSpec spec = PairingAnimationCatalog.GetSpec(PairingControllerModel.JoyCon2, PairingDemoMode.Wireless);

        PairingFrameState a = PairingAnimationCatalog.Evaluate(spec, 1.82);
        PairingFrameState b = PairingAnimationCatalog.Evaluate(spec, 1.82 + spec.CycleSeconds * 3.0);
        PairingFrameState neg = PairingAnimationCatalog.Evaluate(spec, 1.82 - spec.CycleSeconds);

        Assert.Equal(a.SplitProgress, b.SplitProgress, 6);
        Assert.Equal(a.ActorPosition.X, b.ActorPosition.X, 6);
        Assert.Equal(a.ActorPosition.Y, b.ActorPosition.Y, 6);
        Assert.Equal(a.HoldProgress, neg.HoldProgress, 6);
        Assert.Equal(a.LedIntensities[0], b.LedIntensities[0], 6);
    }
}
