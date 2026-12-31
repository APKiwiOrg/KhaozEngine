using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.Gui;

public sealed class WidgetPartStripTests
{
    [Fact]
    public void A_returning_immediate_control_starts_in_its_current_state_after_a_missing_frame()
    {
        var parts = new WidgetPartStrip();
        var bounds = new Rect(10, 10, 40, 24);
        parts.BeginFrame();
        parts.Next(bounds, "button", 0).Transition.Advance(StyleState.Rest, 100, 0);

        parts.BeginFrame();
        ref WidgetPart during = ref parts.Next(bounds, "button", 0);
        during.Transition.Advance(StyleState.Hover, 100, 20);
        ThemeBlend blend = during.Transition.Advance(StyleState.Hover, 100, 45);
        Assert.Equal(StyleState.Rest, blend.From);
        Assert.Equal(StyleState.Hover, blend.To);
        Assert.InRange(blend.Share, 0.01f, 0.99f);

        parts.BeginFrame();
        parts.BeginFrame();
        ThemeBlend returned = parts.Next(bounds, "button", 0).Transition.Advance(StyleState.Pressed, 100, 65);
        Assert.Equal(ThemeBlend.At(StyleState.Pressed), returned);
    }
}
