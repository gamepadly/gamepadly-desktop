using System.Text.Json;
using Gamepadly.Desktop.Core.Model;
using Xunit;

namespace Gamepadly.Desktop.Core.Tests;

public sealed class BackButtonMappingTests
{
    [Fact]
    public void AllTargets_CoversEveryDefinedBackButtonTargetAndMapsToDistinctStandardButtons()
    {
        BackButtonTarget[] defined = Enum.GetValues<BackButtonTarget>();
        Assert.Equal(defined.Length, BackButtonMapping.AllTargets.Count);
        Assert.Equal(BackButtonTarget.None, BackButtonMapping.AllTargets[0]);

        var mappedButtons = new HashSet<ControllerButtons>();
        foreach (BackButtonTarget target in BackButtonMapping.AllTargets)
        {
            ControllerButtons btn = BackButtonMapping.ToControllerButton(target);
            if (target == BackButtonTarget.None)
            {
                Assert.Equal(ControllerButtons.None, btn);
                Assert.Equal(string.Empty, BackButtonMapping.ToShortSymbol(target));
            }
            else
            {
                Assert.NotEqual(ControllerButtons.None, btn);
                Assert.Equal(0u, (uint)(btn & (ControllerButtons.GripLeft | ControllerButtons.GripRight | ControllerButtons.C)));
                Assert.True(mappedButtons.Add(btn), $"Duplicate target mapping for {target}");
                Assert.False(string.IsNullOrWhiteSpace(BackButtonMapping.ToShortSymbol(target)));
            }
        }

        Assert.Equal(18, mappedButtons.Count);
    }

    [Fact]
    public void Apply_UsesOrMergeSemanticsAndNeverDropsPhysicallyHeldButtons()
    {
        var mapping = new BackButtonMapping(BackButtonTarget.A, BackButtonTarget.L3);

        // GL alone -> A pressed
        ControllerButtons glOnly = mapping.Apply(ControllerButtons.GripLeft);
        Assert.True((glOnly & ControllerButtons.A) != 0);
        Assert.True((glOnly & ControllerButtons.LeftStick) == 0);

        // GR alone -> L3 pressed
        ControllerButtons grOnly = mapping.Apply(ControllerButtons.GripRight);
        Assert.True((grOnly & ControllerButtons.LeftStick) != 0);
        Assert.True((grOnly & ControllerButtons.A) == 0);

        // Both physical A + GL held -> releasing GL preserves A; releasing A while holding GL preserves A
        ControllerButtons bothHeld = mapping.Apply(ControllerButtons.A | ControllerButtons.GripLeft);
        Assert.True((bothHeld & ControllerButtons.A) != 0);

        ControllerButtons glReleased = mapping.Apply(ControllerButtons.A);
        Assert.True((glReleased & ControllerButtons.A) != 0);

        ControllerButtons aReleased = mapping.Apply(ControllerButtons.GripLeft);
        Assert.True((aReleased & ControllerButtons.A) != 0);

        ControllerButtons bothReleased = mapping.Apply(ControllerButtons.None);
        Assert.Equal(ControllerButtons.None, bothReleased);

        // Existing GL/GR mappings leave C unassigned.
        ControllerButtons cOnly = mapping.Apply(ControllerButtons.C);
        Assert.Equal(ControllerButtons.C, cOnly);
    }

    [Fact]
    public void CButton_SharesTargetsWithGripsAndPhysicalButtonsUntilAllAreReleased()
    {
        var mapping = new BackButtonMapping(BackButtonTarget.R3, BackButtonTarget.R3, BackButtonTarget.R3);
        const ControllerButtons grips = ControllerButtons.GripLeft | ControllerButtons.GripRight;
        const ControllerButtons c = ControllerButtons.C;
        const ControllerButtons r3 = ControllerButtons.RightStick;

        Assert.Equal(grips | c | r3, mapping.Apply(grips | c));
        Assert.Equal(grips | r3, mapping.Apply(grips));
        Assert.Equal(c | r3, mapping.Apply(c));
        Assert.Equal(c | r3, mapping.Apply(c | r3));
        Assert.Equal(r3, mapping.Apply(r3));
        Assert.Equal(ControllerButtons.None, mapping.Apply(ControllerButtons.None));
        Assert.Equal(BackButtonMapping.None, new BackButtonMapping(CButton: (BackButtonTarget)999).Sanitize());
    }

    [Theory]
    [InlineData("none", true, BackButtonTarget.None)]
    [InlineData("off", true, BackButtonTarget.None)]
    [InlineData("  ", true, BackButtonTarget.None)]
    [InlineData("a", true, BackButtonTarget.A)]
    [InlineData("ZR", true, BackButtonTarget.ZR)]
    [InlineData("l3", true, BackButtonTarget.L3)]
    [InlineData("left-stick", true, BackButtonTarget.L3)]
    [InlineData("RightStick", true, BackButtonTarget.R3)]
    [InlineData("up", true, BackButtonTarget.DPadUp)]
    [InlineData("dpad_left", true, BackButtonTarget.DPadLeft)]
    [InlineData("+", true, BackButtonTarget.Plus)]
    [InlineData("-", true, BackButtonTarget.Minus)]
    [InlineData("screenshot", true, BackButtonTarget.Capture)]
    [InlineData("invalid_btn", false, BackButtonTarget.None)]
    public void TryParseTarget_HandlesCanonicalNamesAliasesAndRejectsUnknown(
        string input,
        bool expectedOk,
        BackButtonTarget expectedTarget)
    {
        bool ok = BackButtonMapping.TryParseTarget(input, out BackButtonTarget parsed);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedTarget, parsed);
    }

    [Fact]
    public void JsonConverter_RoundTripsCanonicalNamesAndSafelyFallsBackOnCorruptValues()
    {
        var sample = new SampleConfig(BackButtonTarget.L3, BackButtonTarget.DPadUp);
        string json = JsonSerializer.Serialize(sample);
        Assert.Contains("\"L3\"", json);
        Assert.Contains("\"DPadUp\"", json);

        SampleConfig? roundTrip = JsonSerializer.Deserialize<SampleConfig>(json);
        Assert.NotNull(roundTrip);
        Assert.Equal(BackButtonTarget.L3, roundTrip!.Left);
        Assert.Equal(BackButtonTarget.DPadUp, roundTrip.Right);

        SampleConfig? resilient = JsonSerializer.Deserialize<SampleConfig>(
            """{"Left":"NotARealButton","Right":"right_stick"}""");
        Assert.NotNull(resilient);
        Assert.Equal(BackButtonTarget.None, resilient!.Left);
        Assert.Equal(BackButtonTarget.R3, resilient.Right);

        SampleConfig? badTypes = JsonSerializer.Deserialize<SampleConfig>(
            """{"Left":9999,"Right":null}""");
        Assert.NotNull(badTypes);
        Assert.Equal(BackButtonTarget.None, badTypes!.Left);
        Assert.Equal(BackButtonTarget.None, badTypes.Right);
    }

    private sealed record SampleConfig(BackButtonTarget Left, BackButtonTarget Right);
}
