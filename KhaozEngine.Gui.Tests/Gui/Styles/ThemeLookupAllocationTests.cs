using KhaozEngine.Gui.Styles;
using KhaozEngine.Render2D.Internal;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

[Collection("AllocSensitive")]
public sealed class ThemeLookupAllocationTests
{
    [Fact]
    public void A_warm_box_frame_reuses_its_recording_storage()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json =>
        {
            Set(json, "styles/box/rest/fill", "\"#444444\"");
            Set(json, "styles/box/hover/fill", """{"from":"top","stops":[[0,"#112233"],[1,"#999999"]]}""");
            Set(json, "styles/box/rest/shadow", """{"color":"#33333380","spread":2}""");
            Set(json, "styles/box/rest/border", """{"color":"#ffffff","width":1,"sides":["top","left"]}""");
            Set(json, "styles/box/change", "120");
        });
        var styles = new ThemeStyles(fixture.Read(), null);
        StyleNumber box = styles.Style("box");
        using var rows = new CanvasRows();
        var draw = new ThemeDrawing(rows);
        using var atlas = new ThemeAtlas([], []);
        void Frame()
        {
            var change = new ThemeTransition();
            rows.Clear();
            draw.BeginFrame(styles, atlas, 1, 0, steady: false);
            draw.EndBox(draw.BeginBox(new(1, 1, 50, 30), box, StyleState.Rest, ref change));
            draw.EndBox(draw.BeginBox(new(1, 1, 50, 30), box, StyleState.Hover, ref change));
            draw.BeginFrame(styles, atlas, 1, 60, steady: false);
            for (int i = 0; i < 20; i++)
                draw.EndBox(draw.BeginBox(new(i, 4, 50, 30), box, StyleState.Hover, ref change));
        }
        Frame();
        AllocAssert.NoPerCallAllocation("Warm theme box frame", Frame);
        Assert.True(rows.Written.Length > 20);
    }

    [Fact]
    public void A_warm_look_up_makes_no_memory()
    {
        using ThemeFixture themes = Neutral();
        var styles = new ThemeStyles(themes.Read(), null);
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
