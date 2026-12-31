using KhaozEngine.Gui.Styles;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemePulseTests
{
    [Theory]
    [InlineData("box", false, 0.25f, 0.75f, 800)]
    [InlineData("box", true, 0.25f, 0.75f, 10000)]
    [InlineData("child", false, 0.5f, 1f, 1000)]
    [InlineData("quiet", false, 0, 0, 0)]
    public void Pulses_resolve_by_state_and_size_table(string style, bool compact, float low, float high, float time)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "sizes/breath.duration", "800");
            Set(json, "sizes/compact/breath.duration", "10000");
            Set(json, "styles/box/pulse", """{"low":0.25,"high":0.75,"time":"$breath.duration"}""");
            Set(json, "styles/child/hover/pulse", """{"low":0.5,"high":1,"time":1000}""");
            Set(json, "styles/quiet/pulse", "\"none\"");
        });
        Theme theme = fixture.Read();
        int row = theme.StyleRow(style, out _);
        Assert.Equal(new ThemePulse(low, high, time), (compact ? theme.Compact : theme.Ordinary).Look(row, StyleState.Hover).Pulse);
    }

    [Theory]
    [InlineData("""{"low":-0.1,"high":1,"time":800}""", "800", "low", "NumberOutOfRange")]
    [InlineData("""{"low":0,"high":1.1,"time":800}""", "800", "high", "NumberOutOfRange")]
    [InlineData("""{"low":0.5,"high":0.25,"time":800}""", "800", "low", "PulseOrder")]
    [InlineData("""{"low":0,"high":1,"time":"$breath.duration"}""", "799", "time", "NumberOutOfRange")]
    [InlineData("""{"low":0,"high":1,"time":10001}""", "800", "time", "NumberOutOfRange")]
    [InlineData("""{"low":0,"high":1}""", "800", "time", "ValueMissing")]
    [InlineData("""{"low":0,"high":1,"time":800,"phase":0}""", "800", "phase", "KeyUnknown")]
    public void A_bad_pulse_names_its_field(string pulse, string compactPeriod, string field, string reason)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "sizes/breath.duration", "800");
            Set(json, "sizes/compact/breath.duration", compactPeriod);
            Set(json, "styles/box/hover/pulse", pulse);
        });

        ThemeRefusedException error = Assert.Throws<ThemeRefusedException>(() => fixture.Read());
        Assert.Equal((reason, "box", "hover", $"pulse.{field}"), (error.Reason.ToString(), error.Name, error.State, error.Field));
    }
}
