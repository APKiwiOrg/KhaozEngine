using System;
using System.Numerics;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D.Internal;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_canvas_kind;
using static KhaozEngine.Native.Interop.khaoz_text_flags;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

[Collection("AllocSensitive")]
[Trait("Category", "Native")]
public sealed class ThemeTextDrawingTests
{
    [Fact]
    public void Label_switches_styles_at_once_while_ink_blends_and_named_text_has_its_own_ink()
    {
        using var rig = new Rig(1.25f);
        var transition = new ThemeTransition();
        rig.Boxes.BeginFrame(rig.Assets, 0, steady: false);
        rig.Boxes.EndBox(rig.Boxes.BeginBox(rig.Bounds, rig.BoxStyle, StyleState.Rest, ref transition));
        rig.Boxes.EndBox(rig.Boxes.BeginBox(rig.Bounds, rig.BoxStyle, StyleState.Hover, ref transition));
        rig.Boxes.BeginFrame(rig.Assets, 25, steady: false);
        var box = rig.Boxes.BeginBox(rig.Bounds, rig.BoxStyle, StyleState.Hover, ref transition);

        rig.Text.Label(rig.Assets, box, "AB", rig.Bounds, rig.Layout);
        Assert.Equal(27.5f, rig.Rows.Tables.Texts[0].style.size);
        Assert.Equal(new Vector4(0.75f, 0, 0.25f, 1), Ink(rig.Rows.Written[^2]));

        rig.Text.Text(rig.Assets, box, rig.Caption, "AB", rig.Bounds, rig.Layout);
        Assert.Equal((Vector4)Hex("#00ff00"), Ink(rig.Rows.Written[^2]));
        var disabled = rig.Boxes.BeginBox(rig.Bounds, rig.BoxStyle, ThemeBlend.At(StyleState.Disabled), false, false, 1);
        rig.Text.Text(rig.Assets, disabled, rig.Caption, "AB", rig.Bounds, rig.Layout);
        Assert.Equal((Vector4)Hex("#80c080"), Ink(rig.Rows.Written[^2]));

        Color chosen = Hex("#fedcba");
        rig.Text.Label(rig.Assets, box, "AB", rig.Bounds, rig.Layout, color: chosen);
        Assert.Equal((Vector4)chosen, Ink(rig.Rows.Written[^2]));
        rig.Text.Text(rig.Assets, disabled, rig.Caption, "AB", rig.Bounds, rig.Layout, color: chosen);
        Assert.Equal((Vector4)chosen, Ink(rig.Rows.Written[^2]));
    }

    [Theory]
    [InlineData(1f, 0, 0, 0)]
    [InlineData(1.25f, 4, 0.5f, 0.5f)]
    [InlineData(1.5f, 8, 1, 1)]
    [InlineData(2f, 2, 1, 0)]
    public void Text_anchors_the_line_box_and_rounds_the_baseline_once_in_device_pixels(float factor, int anchor,
        float horizontal, float vertical)
    {
        using var rig = new Rig(factor);
        rig.Text.Text(rig.Assets, rig.Caption, "AV", rig.Bounds, rig.Layout, (ThemeTextAnchor)anchor);

        var face = rig.Assets.Font(0);
        var lineStyle = rig.Rows.Tables.Texts[0].style;
        float width = face.Measure("AV", lineStyle);
        ref readonly var row = ref rig.Rows.Written[1];
        var logical = face.VerticalMetrics(lineStyle.size / factor);
        float height = rig.Assets.Styles.Look(rig.Caption).LineHeight;
        float ascent = MathF.Round(logical.X, MidpointRounding.AwayFromZero);
        float descent = MathF.Round(logical.Y, MidpointRounding.AwayFromZero);
        float baselineInLine = MathF.Floor((height + ascent - descent) / 2);
        float top = rig.Bounds.Y + (rig.Bounds.W - height) * vertical;
        float baseline = MathF.Round((top + baselineInLine) * factor, MidpointRounding.AwayFromZero);
        Assert.Equal(baseline, row.bounds[1] + face.Metrics(lineStyle.size).ascent, 4);
        Assert.Equal(rig.Bounds.X * factor + (rig.Bounds.Z * factor - width) * horizontal, row.bounds[0], 4);
        Assert.Equal((uint)KHAOZ_CANVAS_CLIP_BEGIN, rig.Rows.Written[0].kind);
        Assert.Equal(rig.Bounds.Z * factor, rig.Rows.Written[0].bounds[2]);
        Assert.Equal((uint)KHAOZ_CANVAS_CLIP_END, rig.Rows.Written[^1].kind);
    }

    [Fact]
    public void Pressed_content_moves_its_clip_and_baseline_together()
    {
        using var rig = new Rig(1.5f);
        rig.Boxes.BeginFrame(rig.Assets, 0, steady: false);
        var normal = rig.Boxes.BeginBox(rig.Bounds, rig.BoxStyle, ThemeBlend.At(StyleState.Rest), false, false, 1);
        rig.Text.Label(rig.Assets, normal, "AB", rig.Bounds, rig.Layout);
        var origin = Position(rig.Rows.Written[0]);
        var letters = Position(rig.Rows.Written[1]);

        rig.Rows.Clear();
        var pressed = rig.Boxes.BeginBox(rig.Bounds, rig.BoxStyle, ThemeBlend.At(StyleState.Pressed), false, false, 1);
        rig.Text.Label(rig.Assets, pressed, "AB", rig.Bounds, rig.Layout);
        Assert.Equal(origin + new Vector2(4.5f, 3), Position(rig.Rows.Written[0]));
        Assert.Equal(letters + new Vector2(4.5f, 3), Position(rig.Rows.Written[1]));
    }

    [Theory]
    [InlineData(2f, 256, 8, 4)]
    [InlineData(8f, 512, 16, 16)]
    [InlineData(float.MaxValue, 512, 16, 10_000_000)]
    public void Canvas_style_stays_within_native_limits_at_large_scales(float factor, float em, float growth, float spacing)
    {
        using var rig = new Rig(factor, rootSize: 128);
        rig.Text.Text(rig.Assets, rig.Caption, "AB", rig.Bounds, rig.Layout);
        var style = rig.Rows.Tables.Texts[0].style;
        Assert.Equal((em, growth, spacing), (style.size, style.thicken, style.spacing));
        Assert.True(rig.Assets.Font(0).Measure("AB", style) > 0);
    }

    [Fact]
    public void Width_and_the_line_limit_keep_the_prefix_and_mark_only_the_truncated_line()
    {
        using var rig = new Rig(1);
        const string value = "one two three four five six seven eight nine ten eleven";
        Vector4 bounds = new(0, 0, 48, 200);
        rig.Text.Text(rig.Assets, rig.Dots, value, bounds, rig.Layout, maxLines: 2);
        Assert.Equal(2, rig.Rows.Tables.Texts.Length);
        Assert.Equal(0u, rig.Rows.Tables.Texts[0].style.flags & (uint)KHAOZ_TEXT_ELLIPSIS);
        Assert.NotEqual(0u, rig.Rows.Tables.Texts[1].style.flags & (uint)KHAOZ_TEXT_ELLIPSIS);
        Assert.True(rig.Layout.Size.X <= bounds.Z);
        Assert.Equal(40, rig.Layout.Size.Y);

        rig.Rows.Clear();
        rig.Text.Text(rig.Assets, rig.Caption, value, bounds, rig.Layout, maxLines: 2);
        Assert.Equal(value, new string(rig.Rows.Tables.Units));
        Assert.Equal(0u, rig.Rows.Tables.Texts[0].style.flags & (uint)KHAOZ_TEXT_ELLIPSIS);
    }

    [Fact]
    public void Line_cache_does_not_put_an_ellipsis_at_the_end_of_an_intermediate_batch()
    {
        using var rig = new Rig(1);
        const string value = "one\ntwo\nthree\nfour\nfive";
        var bounds = new Vector4(0, 0, 100, 120);
        rig.Text.Text(rig.Assets, rig.Dots, value, bounds, rig.Layout);
        Assert.Equal(5, rig.Rows.Tables.Texts.Length);
        foreach (var line in rig.Rows.Tables.Texts)
            Assert.Equal(0u, line.style.flags & (uint)KHAOZ_TEXT_ELLIPSIS);

        rig.Rows.Clear();
        rig.Text.Text(rig.Assets, rig.Dots, value, bounds with { W = 60 }, rig.Layout);
        Assert.Equal(3, rig.Rows.Tables.Texts.Length);
        Assert.NotEqual(0u, rig.Rows.Tables.Texts[2].style.flags & (uint)KHAOZ_TEXT_ELLIPSIS);
    }

    [Fact]
    public void Measurement_uses_the_current_text_width_style_theme_and_factor()
    {
        using var rig = new Rig(1);
        Vector2 Small(string value) => rig.Text.Measure(rig.Assets, rig.Caption, value, 400, rig.Layout);
        Vector2 initial = Small("ii");
        Assert.True(Small("WW").X > initial.X);
        Vector2 wide = rig.Text.Measure(rig.Assets, rig.Dots, "one two three", 200, rig.Layout);
        Vector2 narrow = rig.Text.Measure(rig.Assets, rig.Dots, "one two three", 42, rig.Layout);
        Assert.True(narrow.Y > wide.Y);
        Assert.Equal(initial, Small("ii"));
        Assert.True(rig.Text.Measure(rig.Assets, rig.Larger, "ii", 400, rig.Layout).Y > initial.Y);

        ThemeReloadTests.WaitForPreparation(rig.Assets.Resize(2));
        Assert.True(rig.Assets.ApplyReady());
        rig.Text.Text(rig.Assets, rig.Caption, "ii", rig.Bounds, rig.Layout);
        Assert.Equal(32, rig.Rows.Tables.Texts[0].style.size);

        Assert.Equal(20, Small("ii").Y);
        rig.Fixture.WriteSmall(Main, json => Set(json, "texts/text/size", "24"));
        rig.Fixture.WriteRenderableFont();
        ThemeReloadTests.WaitForPreparation(rig.Assets.CheckForChanges(rig.Fixture.Library));
        Assert.True(rig.Assets.ApplyReady());
        Assert.Equal(30, Small("ii").Y);
    }

    [Fact]
    public void A_warm_text_frame_allocates_nothing()
    {
        using var rig = new Rig(1.5f);
        void Record()
        {
            rig.Rows.Clear();
            rig.Text.Text(rig.Assets, rig.Dots, "First line\nSecond line", rig.Bounds, rig.Layout);
        }

        Record();
        AllocationMeasurement.NoPerCallAllocation("warm theme text", Record);
    }

    private static Vector4 Ink(in khaoz_canvas_row row) => new(row.color[0], row.color[1], row.color[2], row.color[3]);
    [Fact]
    public void Measuring_a_tall_label_keeps_its_lines_when_drawn_into_a_shorter_box()
    {
        using var rig = new Rig(1);
        const string value = "First\nSecond";
        int row = rig.Assets.Styles.Row(rig.Caption);
        rig.Layout.Prepare(rig.Assets, row, value, rig.Bounds.Z, int.MaxValue);
        Assert.Equal(2, rig.Layout.Lines.Count);

        ThemeTextLayout clipped = rig.Layout.ForDrawing(rig.Assets, row, value, rig.Bounds.Z, 1, int.MaxValue);
        Assert.Equal(1, clipped.Lines.Count);
        Assert.Equal(2, rig.Layout.Lines.Count);
        Assert.Same(clipped, rig.Layout.ForDrawing(rig.Assets, row, value, rig.Bounds.Z, 1, int.MaxValue));
        Assert.Same(rig.Layout, rig.Layout.ForDrawing(rig.Assets, row, value, rig.Bounds.Z, rig.Bounds.W, int.MaxValue));
        Assert.Equal(1, rig.Layout.BreakCount);
        Assert.Equal(1, clipped.BreakCount);
    }

    private static Vector2 Position(in khaoz_canvas_row row) => new(row.bounds[0], row.bounds[1]);

    private sealed class Rig : IDisposable
    {
        internal readonly ThemeFixture Fixture = new();
        private readonly TreeViewDrawRig.Device _device = new();
        internal readonly ThemeAssets Assets;
        internal readonly CanvasRows Rows = new();
        internal readonly ThemeTextLayout Layout = new();
        internal readonly ThemeTextDrawing Text;
        internal readonly ThemeDrawing Boxes;
        internal readonly TextNumber Caption, Larger, Dots;
        internal readonly StyleNumber BoxStyle;
        internal readonly Vector4 Bounds = new(8, 12, 100, 48);

        internal Rig(float factor, int rootSize = 16)
        {
            Fixture.WriteSmall(Main, json =>
            {
                json["texts"]!["text"]!["size"] = rootSize;
                Set(json, "texts/text/color", """ "#00ff00" """);
                Set(json, "texts/text/spacing", "2");
                Set(json, "texts/text/thicken", "4");
                Set(json, "texts/larger/size", "22");
                Set(json, "texts/dots", """{"wrap":true,"end":"dots"}""");
                Set(json, "styles/box/rest/ink", """ "#ff0000" """);
                Set(json, "styles/box/hover", """{"ink":"#0000ff","text":"larger","change":100}""");
                Set(json, "styles/box/disabled/ink", """ "#80c080" """);
                Set(json, "styles/box/pressed/move", "[3,2]");
            });
            Fixture.WriteRenderableFont();
            Assets = new ThemeAssets(_device, Fixture.Prepare(factor, keepImages: true));
            BoxStyle = Assets.Styles.Style("box");
            Caption = Assets.Styles.Text("text");
            Larger = Assets.Styles.Text("larger");
            Dots = Assets.Styles.Text("dots");
            Text = new ThemeTextDrawing(Rows);
            Boxes = new ThemeDrawing(Rows);
        }

        public void Dispose()
        {
            Rows.Dispose();
            Assets.Dispose();
            _device.Dispose();
            Fixture.Dispose();
        }
    }
}
