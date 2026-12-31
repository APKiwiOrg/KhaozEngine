using KhaozEngine.Gui.Styles;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

[Collection("AllocSensitive")]
public sealed class ThemeLookupAllocationTests
{
    [Fact]
    public void A_warm_look_up_makes_no_memory()
    {
        using ThemeFixture themes = Neutral();
        var styles = new ThemeStyles(themes.Library, Main);
        StyleNumber window = styles.Style("window"), button = styles.Style("button.primary.unknown");
        TextNumber number = styles.Text("text.number");
        IconNumber close = styles.Icon("close");
        float sum = 0;
        void Frame()
        {
            for (int state = 0; state < StyleStates.Count; state++)
            {
                styles.Compact = !styles.Compact;
                ref readonly StyleLook look = ref styles.Look(button, (StyleState)state);
                foreach (ref readonly PlacedPicture picture in styles.Table.Pictures(look.Light)) sum += picture.Opacity;
                foreach (ref readonly ThemeShadow shadow in styles.Table.Shadows(look.Shadow)) sum += shadow.Soft;
                foreach (ref readonly ThemeStop stop in styles.Table.Stops(styles.Look(window, (StyleState)state).Fill.Stops)) sum += stop.Offset;
                sum += styles.Look(number).Size + styles.Table.Text(look.TextRow).Size + styles.Letter(close);
                sum += styles.Style("button.primary.unknown").Value;
            }
        }
        Frame();

        AllocAssert.NoPerCallAllocation("ThemeStyles look up", () =>
        {
            for (int frame = 0; frame < 200; frame++) Frame();
        });
        Assert.True(sum > 0);
    }
}
