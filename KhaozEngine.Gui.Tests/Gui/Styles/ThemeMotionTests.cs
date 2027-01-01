using System.Numerics;
using KhaozEngine.Gui.Styles;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeMotionTests
{
    [Fact]
    public void Entrance_reverses_without_jumping_or_rewinding()
    {
        ThemeSteps steps = new(true, 200, new(0, 16), 100, 4_000, 0);
        ThemeMotion motion = default;
        motion.Advance(true, 1_000, steps);
        Assert.Equal((0f, steps.From), (motion.Share, motion.Offset));
        motion.Advance(false, 1_100, steps);
        Assert.Equal((.5f, steps.From / 4), (motion.Share, motion.Offset));
        motion.Advance(true, 1_125, steps);
        Assert.Equal((.25f, steps.From / 4), (motion.Share, motion.Offset));
        motion.Advance(true, 1_125, steps);
        Assert.Equal((.25f, steps.From / 4), (motion.Share, motion.Offset));
        motion.Advance(true, 50, steps);
        Assert.Equal((.25f, steps.From / 4), (motion.Share, motion.Offset));
        motion.Advance(true, 1_050, steps);
        Assert.Equal((1f, Vector2.Zero), (motion.Share, motion.Offset));
        motion.Advance(false, 1_050, steps);
        motion.Advance(false, 1_150, steps);
        Assert.Equal(0, motion.Share);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Disabled_or_zero_duration_steps_do_not_animate(bool enabled)
    {
        ThemeMotion motion = default;
        ThemeSteps steps = enabled ? new(true, 0, new(0, 16), 0, 0, 0) : new(false, 200, new(0, 16), 100, 0, 0);
        motion.Advance(true, 25, steps);
        Assert.Equal((1f, Vector2.Zero), (motion.Share, motion.Offset));
        motion.Advance(false, 25, steps);
        Assert.Equal((0f, Vector2.Zero), (motion.Share, motion.Offset));
    }

    [Theory]
    [InlineData(false, 0f)]
    [InlineData(true, 1f)]
    public void Snap_sets_the_visible_endpoint(bool open, float share)
    {
        ThemeMotion motion = default;
        motion.Snap(!open, 0);
        motion.Snap(open, 10);
        Assert.Equal((share, Vector2.Zero), (motion.Share, motion.Offset));
    }

    [Fact]
    public void Steps_resolve_named_sizes_and_inherit()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "sizes/rise", "1024");
            Set(json, "styles/box/steps", """{"come":140,"from":[-1024,"$rise"],"go":90}""");
        });
        Theme theme = fixture.Read();
        int child = theme.StyleRow("child", out _);
        Assert.Equal(new ThemeSteps(true, 140, new(-1024, 1024), 90, 4_000, 0), theme.Ordinary.Look(child, StyleState.Rest).Steps);
    }

    [Theory]
    [InlineData("""{"come":-1}""", "come", nameof(ThemeRefusal.NumberOutOfRange))]
    [InlineData("""{"go":1001}""", "go", nameof(ThemeRefusal.NumberOutOfRange))]
    [InlineData("""{"stay":60001}""", "stay", nameof(ThemeRefusal.NumberOutOfRange))]
    [InlineData("""{"flare":1001}""", "flare", nameof(ThemeRefusal.NumberOutOfRange))]
    [InlineData("""{"from":[-1025,0]}""", "from[0]", nameof(ThemeRefusal.NumberOutOfRange))]
    [InlineData("""{"from":[0,1025]}""", "from[1]", nameof(ThemeRefusal.NumberOutOfRange))]
    [InlineData("""{"from":[0.5,0]}""", "from[0]", nameof(ThemeRefusal.NumberNotWhole))]
    [InlineData("""{"overshoot":1}""", "overshoot", nameof(ThemeRefusal.KeyUnknown))]
    public void Invalid_steps_name_the_field(string steps, string field, string reason)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json => Set(json, "styles/box/steps", steps));
        ThemeRefusedException error = Assert.Throws<ThemeRefusedException>(() => fixture.Read());
        Assert.Equal((reason, "box", $"steps.{field}"), (error.Reason.ToString(), error.Name, error.Field));
    }
}
