using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Imaging;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render2D.Internal;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_canvas_fill_kind;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;
using static KhaozEngine.Native.Interop.khaoz_canvas_sampler;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

[Trait("Category", "Native")]
public sealed class ThemeRecordingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cut_on_one_part_has_no_effect_and_only_the_stretched_picture_uses_linear_sampling(bool stretch)
    {
        using var rig = new Rig("""{"picture":{"name":"a","at":"bottom.right"}}""",
            stretch ? """{"picture":"a"}""" : null, cut: true, margin: true);
        rig.Start();
        rig.Draw.Box(new(3, 5, 30, 20), rig.Style, stretch ? StyleState.Hover : StyleState.Rest);

        khaoz_canvas_row picture = Assert.Single(rig.Rows.Written.ToArray());
        Assert.Equal((uint)KHAOZ_CANVAS_PICTURE, picture.kind);
        Assert.Equal(stretch ? new Vector4(2, 5, 32, 20) : new(30, 23, 4, 2), Bounds(picture));
        Assert.Equal((uint)(stretch ? KHAOZ_CANVAS_LINEAR : KHAOZ_CANVAS_POINT), rig.Rows.Tables.Pictures[0].sampler);
    }

    [Fact]
    public void Steady_pictures_keep_the_first_frame_of_the_box_clock()
    {
        using var rig = new Rig("""{"picture":"a"}""", frames: true);
        rig.Start(clock: 100, steady: false);
        rig.Draw.Box(new(0, 0, 8, 8), rig.Style, StyleState.Rest);
        Vector4 animated = Uv(rig.Rows.Written[0]);
        rig.Start(clock: 100, steady: true);
        rig.Draw.Box(new(0, 0, 8, 8), rig.Style, StyleState.Rest);
        Vector4 first = Uv(rig.Rows.Written[0]);
        rig.Start();
        rig.Draw.Box(new(0, 0, 8, 8), rig.Style, StyleState.Rest);

        Assert.NotEqual(animated, first);
        Assert.Equal(first, Uv(rig.Rows.Written[0]));
    }

    [Fact]
    public void Widget_content_moves_and_uses_the_blended_picture_effects()
    {
        using var rig = new Rig("""{"content":{"tint":"#004000","grey":0.2,"bright":-0.4,"opacity":0.5}}""",
            """{"content":{"tint":"#80c000","grey":0.6,"bright":0.4,"opacity":1},"move":[4,-2]}""");
        var blend = BeginHover();
        rig.Start(clock: 25);
        ThemeBox box = rig.Draw.BeginBox(new(3, 5, 30, 20), rig.Style, StyleState.Hover, ref blend);
        rig.Draw.Content(box, rig.Assets.Atlas.Texture(0), new(10, 12, 4, 6), new(0, 0, 1, 1), linear: true);
        rig.Draw.EndBox(box);

        Assert.Equal(new Vector4(4, 5, 30, 20), box.Bounds);
        khaoz_canvas_row content = Assert.Single(rig.Rows.Written.ToArray());
        Assert.Equal(new Vector4(11, 12, 4, 6), Bounds(content));
        Assert.Equal(0.3f, content.extra[10], 5);
        Assert.Equal(-0.2f, content.extra[11], 5);
        Assert.Equal(32f / 255, content.color[0], 2);
        Assert.Equal(96f / 255, content.color[1], 2);
        Assert.Equal(0.625f, content.color[3], 5);
        Assert.Equal((uint)KHAOZ_CANVAS_LINEAR, rig.Rows.Tables.Pictures[0].sampler);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Incompatible_pictures_switch_on_reversal_while_covers_fade_out(bool reverse)
    {
        using var rig = new Rig("""{"picture":"a","cover":"a"}""", """{"picture":"b","cover":"none"}""", unequal: true);
        var transition = BeginHover();
        rig.Start(clock: 25);
        rig.Draw.Box(new(0, 0, 24, 20), rig.Style, reverse ? StyleState.Rest : StyleState.Hover, ref transition);
        khaoz_canvas_row[] pictures = rig.Rows.Written.ToArray();

        Assert.Equal(2, pictures.Length);
        Assert.Equal(rig.Assets.Atlas.Image(reverse ? 0 : 1).Frames[0], Uv(pictures[0]));
        Assert.Equal(0.75f, pictures[1].color[3]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_picture_mix_accounts_for_both_layer_opacities_and_ignores_a_one_part_cut(bool cut)
    {
        using var rig = new Rig("""{"picture":{"name":"a","opacity":0.4}}""", """{"picture":{"name":"b","opacity":0.8}}""", cut: cut);
        var transition = BeginHover();
        rig.Start(clock: 25);
        rig.Draw.Box(new(0, 0, 24, 20), rig.Style, StyleState.Hover, ref transition);

        Assert.Equal(0.5f, Assert.Single(rig.Rows.Written.ToArray()).color[3], 5);
        khaoz_canvas_fill mix = Assert.Single(rig.Rows.Tables.Fills.ToArray());
        Assert.Equal((uint)KHAOZ_CANVAS_FILL_PICTURE_MIX, mix.kind);
        Assert.Equal(0.4f, mix.tile[0], 5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_bar_cuts_its_light_and_preserves_the_other_three_sides(bool window)
    {
        using var rig = new Rig("""{"light":{"name":"a","over":[4,4,4,4]},"shadow":{"color":"#ffffff","spread":6},"pulse":{"time":800,"low":0.2,"high":1}}""");
        rig.Start(clock: 400);
        if (window) rig.Draw.BeginWindow(new(0, 0, 60, 60));
        rig.Draw.Bar(new(10, 10, 24, 20), rig.Style, rig.Style, StyleState.Rest, 0.5f, Vector2.Zero);
        if (window) rig.Draw.EndWindow();

        khaoz_canvas_row[] rows = rig.Rows.Written.ToArray();
        Vector4 clip = Bounds(rows[0]);
        Assert.True(clip.X <= 4 && clip.Y <= 4 && clip.Y + clip.W >= 36);
        Assert.Equal(22, clip.X + clip.Z);
        int light = System.Array.FindIndex(rows, row => (row.flags & CanvasRows.Additive) != 0);
        Assert.True(light > 0);
        Assert.Equal(0.2f, rows[light].color[3], 5);
        if (window)
            Assert.Equal(clip, Bounds(rows[light - 1]));
        else
            Assert.Equal((uint)KHAOZ_CANVAS_CLIP_END, rows[light + 1].kind);
    }

    [Fact]
    public void A_new_frame_discards_leftover_light_and_nested_lights_end_with_their_window()
    {
        using var rig = new Rig("""{"light":"a"}""");
        rig.Start();
        rig.Draw.BeginWindow(new(0, 0, 20, 20));
        rig.Draw.BeginScroll(new(0, 0, 4, 4));
        rig.Draw.Box(new(0, 0, 8, 8), rig.Style, StyleState.Rest);
        rig.Start();
        rig.Draw.BeginWindow(new(0, 0, 20, 20));
        rig.Draw.BeginWindow(new(4, 4, 12, 12));
        rig.Draw.Box(new(4, 4, 12, 12), rig.Style, StyleState.Rest, window: true);
        rig.Draw.EndWindow();
        Rig.AssertLight(rig.Rows.Written[0]);
        rig.Draw.EndWindow();

        Assert.Single(rig.Rows.Written.ToArray());
    }

    private static ThemeTransition BeginHover()
    {
        var transition = new ThemeTransition();
        transition.Advance(StyleState.Rest, 100, 0);
        transition.Advance(StyleState.Hover, 100, 0);
        return transition;
    }

    private static Vector4 Bounds(khaoz_canvas_row row) => new(row.bounds[0], row.bounds[1], row.bounds[2], row.bounds[3]);

    private static Vector4 Uv(khaoz_canvas_row row) => new(row.parameters[0], row.parameters[1], row.parameters[2], row.parameters[3]);

    private sealed class Rig : System.IDisposable
    {
        private readonly ThemeFixture _fixture = new();
        private readonly TreeViewDrawRig.Device _device = new();
        internal readonly CanvasRows Rows = new();
        internal readonly ThemeAssets Assets;
        internal readonly ThemeDrawing Draw;
        internal readonly StyleNumber Style;

        internal Rig(string rest, string? hover = null, bool cut = false, bool frames = false, bool unequal = false, bool margin = false)
        {
            _fixture.WriteFile("a.png", PngWriter.Encode(new byte[32], 4, 2));
            _fixture.WriteFile("b.png", PngWriter.Encode(new byte[unequal ? 16 : 32], unequal ? 2 : 4, 2));
            _fixture.WriteSmall(Main, json =>
            {
                Set(json, "pictures/a", """{"file":"a.png","density":1}""");
                if (cut) Set(json, "pictures/a/cut", "[1,0,1,0]");
                if (margin) Set(json, "pictures/a/over", "[1,0,1,0]");
                if (frames) Set(json, "pictures/a/frames", """{"count":2,"columns":2,"per.second":10}""");
                Set(json, "pictures/b", """{"file":"b.png","density":1}""");
                Set(json, "styles/box/rest", rest);
                Set(json, "styles/box/hover", hover);
                Set(json, "styles/box/change", "100");
            });
            _fixture.WriteRenderableFont();
            Assets = new ThemeAssets(_device, PreparedTheme.Read(_fixture.Library, Main, 1, notices: false));
            Draw = new ThemeDrawing(Rows);
            Style = Assets.Styles.Style("box");
        }

        internal void Start(double clock = 0, bool steady = false)
        {
            Rows.Clear();
            Draw.BeginFrame(Assets, clock, steady);
        }

        internal static void AssertLight(khaoz_canvas_row row) => Assert.NotEqual(0u, row.flags & CanvasRows.Additive);

        public void Dispose()
        {
            Assets.Dispose();
            _device.Dispose();
            _fixture.Dispose();
        }
    }
}
