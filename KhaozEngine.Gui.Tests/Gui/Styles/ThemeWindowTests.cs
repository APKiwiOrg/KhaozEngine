using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gui.Styles;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Render2D;
using KhaozEngine.Imaging;
using KhaozEngine.Windowing;
using System.Numerics;
using KhaozEngine.Primitives;
using Xunit;
using static KhaozEngine.Tests.Gui.ThemeFixture;

namespace KhaozEngine.Tests.Gui;

[Trait("Category", "Native")]
public sealed class ThemeWindowTests
{
    [Fact]
    public void Plain_is_embedded_and_a_disk_theme_can_extend_it()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","styles":{"panel.custom":{"parent":"box","rest":{"fill":"#2468ac"}}}}
            """)!);
        using var surface = new TreeViewDrawRig();
        using var window = new WindowTheme(surface.Batch, fixture.Library, Main);
        ThemeAssets assets = window.Assets;
        Theme theme = assets.Styles.Theme;
        Assert.Empty(theme.Pictures);
        Assert.Same(assets.Font(0), assets.Font(1));
        Assert.True(assets.Font(0).Metrics(16).ascent > 0);
        Assert.Equal(Hex("#2468ac"), Fill(assets, "panel.custom"));
        Assert.Throws<ArgumentException>(() => fixture.Library.Register(ThemeLibrary.Plain, fixture.Root));
    }

    [Fact]
    public void Attached_theme_uses_player_settings_when_the_host_prepares_before_drawing()
    {
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, new ThemeLibrary(), ThemeLibrary.Plain);
        var font = theme.Font("text");
        float height = font.LineHeight;
        theme.PlayerSize = 3;
        theme.ReduceMotion = true;

        surface.Batch.FrameTheme!.Prepare(1280, 720, 81, 2, 2, 1);

        Assert.Same(font, theme.Font("text"));
        Assert.Equal(height * 1.5f, font.LineHeight);
        Assert.True(theme.Steady);
        Assert.Equal(81, theme.Clock);
    }

    [Fact]
    public void Plain_defines_the_existing_engine_styles()
    {
        Theme theme = ThemeReader.Read(new ThemeLibrary(), ThemeLibrary.Plain);
        const string styles = """
            box text text.title text.heading text.label text.quiet text.number text.positive text.negative text.warning
            text.link scrim window window.title window.close window.footer window.divider dialog button button.primary
            button.quiet button.danger button.icon tab tab.strip segment list list.row list.group field field.error
            field.caret field.selection dropdown menu menu.row menu.title toggle toggle.knob checkbox slider slider.fill
            slider.knob scrollbar scrollbar.knob bar bar.fill bar.front bar.loss bar.mark slot slot.empty slot.drop
            slot.count slot.key slot.cooldown drag tooltip tooltip.title tooltip.divider toast toast.warning toast.danger
            toast.timer chat chat.input radial.segment radial.centre badge keycap sheet sheet.handle overlay overlay.row
            """;
        foreach (string style in styles.Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            theme.StyleRow(style, out bool known);
            Assert.True(known, style);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_shared_legacy_font_follows_the_last_window_even_after_detaching_its_theme(bool themedFirst)
    {
        using var first = new TreeViewDrawRig();
        using var second = new TreeViewDrawRig();
        first.Font.Surface = first.Batch;
        using var theme = WindowTheme.Attach(first.Batch, new ThemeLibrary(), ThemeLibrary.Plain);
        theme.BeginFrame(400, 300, milliseconds: 0);
        var tabs = new TabBar([LocalizedText.Raw("A")], first.Font, new(10, 10, 100, 20));
        float themedGap = tabs.Spacing;
        Assert.True(themedGap > 0);

        if (themedFirst)
        {
            Draw(first);
            Assert.Equal(themedGap, tabs.Spacing);
        }
        Draw(second);
        Assert.Equal(0, tabs.Spacing);
        Draw(first);
        Assert.Equal(themedGap, tabs.Spacing);
        theme.Dispose();
        Assert.Equal(0, tabs.Spacing);

        void Draw(TreeViewDrawRig rig)
        {
            rig.Batch.NewFrame(rig.CommandList, 400, 300);
            rig.Batch.Begin();
            tabs.Draw(rig.Batch, rig.White);
            rig.Batch.End();
        }
    }

    [Fact]
    public void Explicit_zero_padding_and_a_hover_text_style_survive_resolution()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","styles":{
              "test":{"pad":0,"text":"text.label","hover":{"text":"text.title"}},
              "without-pad":{"text":"text.label"}}}
            """)!);
        using var surface = new TreeViewDrawRig();
        using var theme = WindowTheme.Attach(surface.Batch, fixture.Library, Main);
        theme.BeginFrame(400, 400, milliseconds: 0);
        var bounds = new Rect(5, 5, 130, 40);

        Assert.Equal(bounds, WidgetPaint.Content(bounds, "test", surface.Font, surface.Batch, 7, 8));
        Assert.Equal(new Rect(12, 13, 116, 24),
            WidgetPaint.Content(bounds, "without-pad", surface.Font, surface.Batch, 7, 8));
        Assert.True(theme.PartFont("test", ThemePass.Default, state: StyleState.Hover).LineHeight >
            theme.PartFont("test", ThemePass.Default).LineHeight);
    }

    [Fact]
    public void A_focused_area_reveals_its_caret_after_reflow_then_respects_manual_scroll()
    {
        using var surface = new TreeViewDrawRig();
        surface.Font.Surface = surface.Batch;
        using var theme = WindowTheme.Attach(surface.Batch, new ThemeLibrary(), ThemeLibrary.Plain);
        theme.BeginFrame(1000, 400, milliseconds: 0);
        var area = new TextArea(new(0, 0, 980, 240), surface.Font, surface.Font);
        area.Focus();
        area.SetText(new string('W', 120));
        var pointer = new Pointer();
        area.Update(pointer, InputState.Empty, 0);
        Assert.Equal(0, area.ScrollY);

        area.Bounds = new(0, 0, 90, 48);
        area.Update(pointer, InputState.Empty, 0);
        Assert.True(area.ScrollY > 0);

        var keys = new HashSet<Key>();
        var mouse = new HashSet<MouseButton>();
        var wheel = new InputState(keys, keys, keys, mouse, mouse, new Vector2(20, 20), Vector2.Zero, 100, 1000, 400);
        pointer.Update(wheel);
        area.Update(pointer, wheel, 0);
        area.Update(pointer, InputState.Empty, 0);
        Assert.Equal(0, area.ScrollY);
    }

    [Fact]
    public void Context_menu_sizes_rows_from_the_attached_theme_before_a_draw()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","styles":{"menu.row":{"min":[120,61],"text":"text.title"}}}
            """)!);
        using var surface = new TreeViewDrawRig();
        SpriteFont oldFont = surface.Font;
        oldFont.Surface = surface.Batch;
        var context = new ContextMenu(oldFont, oldFont) { Viewport = new(400, 400) };
        context.Open(new StringId("Title"), [ContextMenuEntry.Of(new StringId("An entry"))], new(40, 40));
        float before = context.EntryBounds(0).Height;

        using var theme = WindowTheme.Attach(surface.Batch, fixture.Library, Main);
        theme.BeginFrame(400, 400, milliseconds: 0);

        Assert.True(before < 61);
        Assert.True(context.EntryBounds(0).Height >= 61);
        Assert.Equal(context.Bounds.Bottom, context.EntryBounds(0).Bottom, 3);
    }

    [Fact]
    public void Resize_uses_the_admitted_images_after_the_source_has_gone()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteSmall(Main, json => Set(json, "pictures/test", """{"file":"test.png","density":1}"""));
        fixture.WriteRenderableFont();
        fixture.WriteFile("test.png", PngWriter.Encode(new byte[32], 4, 2));
        using var surface = new TreeViewDrawRig();
        using var theme = new WindowTheme(surface.Batch, fixture.Library, Main, development: false);
        ThemeAssets assets = theme.Assets;
        ThemeAtlas old = assets.Atlas;
        File.Delete(Path.Combine(fixture.Folder(), "test.png"));

        theme.BeginFrame(1920, 1080, 1, 0, steady: false);
        Assert.False(assets.Styles.Compact);
        theme.BeginFrame(3840, 2160, 1, 16, steady: true);
        Assert.True(theme.Steady);
        Assert.Equal(16, theme.Clock);
        Assert.Equal(2, theme.Factor);
        Assert.Same(old, assets.Atlas);
        ref readonly ThemeAtlasImage picture = ref old.Image(0);
        Assert.Equal(8, old.Layout(picture, theme.Factor).X.Pixels);
        AwaitPreparation(theme);

        theme.BeginFrame(3840, 2160, 1, 32, steady: true);
        Assert.NotSame(old, assets.Atlas);
        Assert.Equal(8, assets.Atlas.Image(0).Layout.X.Pixels);
        theme.BeginFrame(1280, 720, 1.25f, 48, steady: true);
        Assert.Equal(1.25f, theme.Factor);
        Assert.True(assets.Styles.Compact);
    }

    [Fact]
    public void Batches_on_the_same_device_have_independent_theme_frames()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","styles":{"box":{"rest":{"fill":"#123456"}}}}
            """)!);
        using var surface = new TreeViewDrawRig();
        using var other = new SpriteBatch(surface.Batch.Device, new GpuOutputDescription(null, GpuPixelFormat.R8G8B8A8UNorm));
        using var first = new WindowTheme(surface.Batch, fixture.Library, ThemeLibrary.Plain);
        using var second = new WindowTheme(other, fixture.Library, Main);
        first.BeginFrame(1280, 720, 1, 1200, steady: false);
        second.BeginFrame(3840, 2160, 1, 2300, steady: true);

        Assert.NotEqual(Fill(first.Assets, "box"), Fill(second.Assets, "box"));
        Assert.Equal(Hex("#123456"), Fill(second.Assets, "box"));
        Assert.True(first.Assets.Styles.Compact);
        Assert.False(second.Assets.Styles.Compact);
        Assert.Equal((1200d, false), (first.Clock, first.Steady));
        Assert.Equal((2300d, true), (second.Clock, second.Steady));
        first.Dispose();
        Assert.Same(second, other.FrameTheme);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_frame_clock_controls_development_reload_and_a_refusal_keeps_the_live_theme(bool development)
    {
        using var fixture = new ThemeFixture();
        fixture.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","styles":{"panel":{"rest":{"fill":"#202122"}}}}
            """)!);
        using var surface = new TreeViewDrawRig();
        using var sink = new Entries();
        using var log = new LogManager(new LoggerOptions { Sinks = { sink }, Synchronous = true });
        using var theme = new WindowTheme(surface.Batch, fixture.Library, Main, log.GetLogger("Theme"), development);
        theme.BeginFrame(1024, 768, 1, 0, steady: false);
        var previous = Fill(theme.Assets, "panel");
        SpriteFont font = theme.Font("text.label");
        float width = font.Measure("Wider").X;
        float wrapWidth = width + 1;
        Assert.Single(TextLayout.Wrap(font, "Wider", wrapWidth, hardBreak: true));
        fixture.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","styles":{"panel":{"rest":{"fill":"#xx"}}}}
            """)!);
        theme.BeginFrame(1024, 768, 1, 999, steady: false);
        Assert.Null(theme.PendingPreparation);
        theme.BeginFrame(1024, 768, 1, 1000, steady: false);
        if (development)
            Assert.Throws<ThemeRefusedException>(() => AwaitPreparation(theme));
        else
            Assert.Null(theme.PendingPreparation);
        theme.BeginFrame(1024, 768, 1, 1001, steady: false);
        Assert.Equal(previous, Fill(theme.Assets, "panel"));

        if (development)
        {
            var refusal = Assert.IsType<ThemeRefusedException>(Assert.Single(sink.Messages).Exception);
            Assert.Equal(("theme.json", "panel", "rest", "fill"), (refusal.File, refusal.Name, refusal.State, refusal.Field));
        }
        else
            Assert.Empty(sink.Messages);

        fixture.WriteFile(ThemeLibrary.FileName, """
            { "format":1, "extends":"plain", "styles":{"panel":{"rest":{"fill":"#xx"}}}}
            """u8);
        theme.BeginFrame(1024, 768, 1, 2000, steady: false);
        if (development) Assert.Throws<ThemeRefusedException>(() => AwaitPreparation(theme));
        theme.BeginFrame(1024, 768, 1, 2001, steady: false);
        Assert.Equal(development ? 1 : 0, sink.Messages.Count);

        fixture.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","texts":{"text.label":{"size":36}},"styles":{"panel":{"rest":{"fill":"#336699"}},"panel.new":{}}}
            """)!);
        theme.BeginFrame(1024, 768, 1, 3000, steady: false);
        if (development) AwaitPreparation(theme);
        theme.BeginFrame(1024, 768, 1, 3001, steady: false);
        Assert.Equal(development ? Hex("#336699") : previous, Fill(theme.Assets, "panel"));
        Assert.Same(font, theme.Font("text.label"));
        if (development)
        {
            Assert.True(font.Measure("Wider").X > width);
            Assert.True(TextLayout.Wrap(font, "Wider", wrapWidth, hardBreak: true).Count > 1);
        }
        else
        {
            Assert.Equal(width, font.Measure("Wider").X);
            Assert.Single(TextLayout.Wrap(font, "Wider", wrapWidth, hardBreak: true));
        }
        Assert.Equal(development ? 1 : 0, sink.Messages.Count);
    }

    [Fact]
    public void Installing_a_first_picture_resizes_the_atlas_to_the_current_frame_factor()
    {
        using var fixture = new ThemeFixture();
        fixture.WriteTheme(JsonNode.Parse("""{"format":1,"extends":"plain"}""")!);
        using var surface = new TreeViewDrawRig();
        using var theme = new WindowTheme(surface.Batch, fixture.Library, Main);
        theme.BeginFrame(3840, 2160, 1, 0, steady: true);
        Assert.Empty(theme.Assets.Styles.Theme.Pictures);

        fixture.WriteTheme(JsonNode.Parse("""
            {"format":1,"extends":"plain","pictures":{"test":{"file":"test.png","density":1}}}
            """)!);
        fixture.WriteFile("test.png", PngWriter.Encode(new byte[32], 4, 2));
        _ = theme.Assets.CheckForChanges(fixture.Library, 1);
        AwaitPreparation(theme);
        theme.BeginFrame(3840, 2160, 1, 16, steady: true);
        AwaitPreparation(theme);
        theme.BeginFrame(3840, 2160, 1, 32, steady: true);

        Assert.Equal(2, theme.Assets.Factor);
        Assert.Equal(8, theme.Assets.Atlas.Image(0).Layout.X.Pixels);
    }

    private static void AwaitPreparation(WindowTheme theme)
    {
        Assert.NotNull(theme.PendingPreparation);
        theme.PendingPreparation.GetAwaiter().GetResult();
    }

    private static Primitives.Color Fill(ThemeAssets assets, string style) =>
        assets.Styles.Look(assets.Styles.Style(style), StyleState.Rest).Fill.Color;

    private sealed class Entries : ILogSink
    {
        internal List<LogEntry> Messages { get; } = [];
        public void Emit(in LogEntry entry) => Messages.Add(entry);
        public void Flush() { }
        public void Dispose() { }
    }
}
