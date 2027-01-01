using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using Xunit;
using KhaozEngine.Primitives;

namespace KhaozEngine.Tests.Gui
{
    /// <summary>Headless button caption fitting and scaling coverage.</summary>
    public class ButtonScaleTests
    {
        static readonly Rect Btn = new(100, 100, 120, 40);

        [Fact]
        public void Button_insets_give_way_until_the_cap_for_ellipsis()
        {
            Rect outer = new(10, 10, 80, 30), content = new(28, 12, 44, 26);
            Assert.Equal(content, WidgetMetrics.FitSides(outer, content, 40, 4));
            Assert.Equal(new Rect(20, 12, 60, 26), WidgetMetrics.FitSides(outer, content, 60, 4));
            Assert.Equal(new Rect(14, 12, 72, 26), WidgetMetrics.FitSides(outer, content, 90, 4));
        }

        [Theory]
        [InlineData(false, .8f)]
        [InlineData(false, 1f)]
        [InlineData(false, 1.6f)]
        [InlineData(true, .8f)]
        [InlineData(true, 1f)]
        [InlineData(true, 1.6f)]
        public void A_caption_only_ellipsizes_when_the_width_is_short(bool icon, float scale)
        {
            for (int i = 0; i < 200; i++)
            {
                const float margin = 4;
                float label = (9.13f + i * .731f) * scale;
                float extras = icon ? 17.19f * scale + 7.33f : 0;
                float desired = extras + label;
                var bounds = new Rect(503.17f, 20, 2 * margin + desired, 40);
                float available = (bounds.Right - margin) - (bounds.X + margin);
                Assert.True(WidgetMetrics.LabelFits(desired, available));
                Assert.False(WidgetMetrics.LabelFits(desired, available - 1));
            }
        }

        [Fact]
        public void LabelScale_defaults_to_one()
        {
            var btn = new Button(Btn, LocalizedText.Raw("Go"), null!);
            Assert.Equal(1f, btn.LabelScale);
        }
    }
}
