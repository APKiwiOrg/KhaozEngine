using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using KhaozEngine.App;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Chat;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeLifecycleRecordTests : RecordTest
{
    private static readonly Rect Bounds = new(20, 21, 220, 87);

    [Fact]
    public void Theme_names_and_scope_recovery_match_the_record()
    {
        var output = new StringBuilder("canvas-lifecycle-v1\n");
        RecordReload(output);
        RecordFontReload(output);
        RecordQueuedScale(output);
        RecordUnthemed(output);
        string clean = RecordAfterFailure(null).Rows;
        output.Append(clean);
        foreach (Scope scope in Enum.GetValues<Scope>())
        {
            var recovered = RecordAfterFailure(scope);
            string expected = clean.Replace("case=clean\t", $"case={scope}\t", StringComparison.Ordinal);
            string? recovery = RecordGolden.Difference(scope.ToString(), expected, recovered.Rows);
            Assert.True(recovery is null, recovery);
            output.Append(recovered.Rows);
            output.Append("warnings=").Append(recovered.Warnings).Append('\n');
        }
        string? difference = RecordGolden.Check("ThemeLifecycle", output.ToString());
        Assert.True(difference is null, difference);
    }

    private static void RecordReload(StringBuilder output)
    {
        using var fixture = new CanvasRecordFixture();
        fixture.Theme.WriteSmall(ThemeFixture.Main, json =>
        {
            ThemeFixture.Set(json, "styles/window.close", """{"min":[12,12]}""");
            ThemeFixture.Set(json, "styles/record.button", """{"rest":{"fill":"#385e91"}}""");
            ThemeFixture.Set(json, "icons/font", "\"plain\"");
            ThemeFixture.Set(json, "icons/names/close", "\"0058\"");
        });
        fixture.Theme.WriteRenderableFont();
        using var warnings = new RecordedWarnings();
        using var log = new LogManager(new LoggerOptions { Sinks = { warnings }, Synchronous = true });
        using var scene = new CanvasRecordScene(fixture, 0, log.GetLogger("Theme"), development: true);
        Frame frame = new();
        scene.Theme.BeginFrame(frame, milliseconds: 0);
        scene.Theme.BeginFrame(frame.Width, frame.Height, 1, 0, steady: false);
        Assert.Throws<ArgumentException>("name", () => fixture.Theme.Library.Register("INVALID", fixture.Theme.Root));
        Assert.Throws<ArgumentException>("name", () => fixture.Theme.Library.Register(ThemeFixture.Main, fixture.Theme.Root));
        warnings.Clear();
        StyleNumber number = scene.Theme.Assets.Styles.Style("record.button");
        Record("names-present", 0);
        var original = JsonNode.Parse(File.ReadAllText(Path.Combine(fixture.Theme.Root, ThemeFixture.Main, "theme.json")))!.AsObject();
        var missing = original.DeepClone().AsObject();
        missing["styles"]!.AsObject().Remove("record.button");
        missing["icons"]!["names"]!.AsObject().Remove("close");
        fixture.Theme.WriteTheme(missing);
        ReloadAt(1000);
        Record("names-missing", 1001);
        Assert.Equal(number, scene.Theme.Assets.Styles.Style("record.button"));
        fixture.Theme.WriteFile("theme.json", "{"u8);
        ReloadAt(2000);
        Record("refused-reload", 2001);
        Assert.Equal(number, scene.Theme.Assets.Styles.Style("record.button"));
        fixture.Theme.WriteTheme(original);
        ReloadAt(3000);
        Record("names-restored", 3001);
        Assert.Equal(number, scene.Theme.Assets.Styles.Style("record.button"));
        ReloadAt(4000);
        Record("no-file-change", 4001);
        File.Delete(Path.Combine(fixture.Theme.Root, ThemeFixture.Main, "plain.ttf"));
        ReloadAt(5000);
        Record("font-file-missing", 5001);

        void Record(string name, double time)
        {
            scene.Record(new(name, 0, WidgetState.Rest), output, s => s.At(time, () =>
            {
                ThemeDraw.Box(s.Batch, Bounds, "record.button", WidgetState.Rest);
                _ = s.Theme.Font("record.unlisted-text");
                ThemeDraw.Text(s.Batch, Bounds, "record.unlisted-text", LocalizedText.Raw("Fallback"));
                PanelFrame.DrawClose(s.Batch, s.White, new(175, 27, 30, 31), false);
                ThemeDraw.Icon(s.Batch, Bounds, "record.unlisted-icon");
                ThemeDraw.Icon(s.Batch, Bounds, "record.unlisted-icon");
            }));
            output.Append("warnings=").Append(warnings.Count).Append('\n');
            warnings.Clear();
        }

        void ReloadAt(double time)
        {
            scene.Theme.BeginFrame(scene.Width, scene.Height, time);
            if (scene.Theme.PendingPreparation is not Task pending) return;
            try { pending.GetAwaiter().GetResult(); }
            catch (ThemeRefusedException) { }
        }
    }

    private static void RecordFontReload(StringBuilder output)
    {
        using var fixture = new CanvasRecordFixture();
        using var scene = new CanvasRecordScene(fixture, 0, development: true);
        SpriteFont font = scene.FontOf("text");
        var area = new TextArea(new(20, 100, 120, 60), font, font);
        area.SetText("words that wrap in the box");
        scene.Record(new("another-font-file", 0, WidgetState.Rest), output, s =>
        {
            void Draw(double time) => s.At(time, () =>
            {
                ThemeDraw.Text(s.Batch, Bounds, "text", LocalizedText.Raw("Gate"));
                area.Draw(s.Batch, s.White);
                new Label(Bounds, LocalizedText.Raw("Forge"), font).Draw(s.Batch);
                s.Note("width", RecordBits.Float(font.Measure("Forge").X));
            });
            Draw(0);
            fixture.Theme.WriteFile("primary.ttf", MappedFont.Shifted());
            s.Before(1000, () => { });
            s.Theme.PendingPreparation?.GetAwaiter().GetResult();
            Draw(1010);
        });
    }

    private static void RecordQueuedScale(StringBuilder output)
    {
        using var fixture = new CanvasRecordFixture();
        using var warnings = new RecordedWarnings();
        using var log = new LogManager(new LoggerOptions { Sinks = { warnings }, Synchronous = true });
        using var scene = new CanvasRecordScene(fixture, 0, log.GetLogger("Theme"));
        ThemeAssets assets = scene.Theme.Assets;
        Task first = assets.Resize(1.25f);
        Task obsolete = assets.Resize(1.5f);
        Task latest = assets.Resize(2);
        Assert.ThrowsAny<OperationCanceledException>(() => obsolete.GetAwaiter().GetResult());
        first.GetAwaiter().GetResult();
        Assert.True(assets.ApplyReady());
        latest.GetAwaiter().GetResult();
        Assert.True(assets.ApplyReady());
        scene.Theme.PlayerSize = 2;
        scene.Record(new("queued-scale", 0, WidgetState.Rest), output, s => s.At(110, () =>
        {
            SpriteFont font = s.Theme.Font("text", ThemePass.Pixels);
            output.Append("pixel-font-width=").Append(RecordBits.Float(font.Measure("Resized").X)).Append('\n');
            output.Append("compact=").Append(assets.Styles.Compact ? 1 : 0).Append('\n');
            var label = new Label(Bounds, LocalizedText.Raw("Resized"), font);
            label.Draw(s.Batch);
        }));
        scene.RefuseTextureUpload = true;
        assets.Resize(1.5f).GetAwaiter().GetResult();
        scene.Theme.BeginFrame(scene.Width, scene.Height, 120);
        scene.RefuseTextureUpload = false;
        output.Append("case=atlas-upload-refused\n");
        ThemeReaderRecordTests.WriteRefusal(output, warnings.Refusal);
        Assert.Equal(2, assets.Factor);

        var closed = fixture.Theme.Prepare();
        closed.Dispose();
        Assert.Throws<ObjectDisposedException>(() => new ThemeAssets(scene.Batch.Device, closed));
        Task pending = assets.Resize(1.25f);
        scene.Theme.Dispose();
        pending.GetAwaiter().GetResult();
    }

    private static void RecordUnthemed(StringBuilder output)
    {
        using var surface = new TreeViewDrawRig();
        var batch = surface.Batch;
        bool recorded = false;
        batch.CanvasRecorder = rows => recorded |= !rows.Written.IsEmpty;
        batch.NewFrame(surface.CommandList, 400, 300);
        batch.Begin();
        Assert.False(ThemeDraw.Box(batch, Bounds, "record.button"));
        Assert.False(ThemeDraw.Icon(batch, Bounds, "close"));
        var caption = LocalizedText.Raw("Legacy draw");
        var menu = new ContextMenu(surface.Font, surface.Font) { Viewport = new(400, 300) };
        menu.Open(caption, [ContextMenuEntry.Of(caption)], new(30, 30));
        Rect menuBounds = menu.Bounds;
        menu.Draw(batch, surface.White);
        var popup = new PopupPanel { Viewport = new(400, 300), TitleFont = surface.Font, BodyFont = surface.Font };
        popup.SetRows([PopupRow.Stat(caption, caption, Vector4.One)]);
        popup.Draw(batch, surface.White, new Pointer());
        var chat = new ChatBox(new ChatHistory(2), Bounds, surface.Font);
        chat.Draw(batch, surface.White);
        var stack = new ToastStack();
        stack.Show(caption);
        new ToastView(stack, surface.Font).Draw(batch, surface.White, surface.Font);
        var tooltip = new Tooltip(surface.Font, surface.Font) { Viewport = new(400, 300) };
        tooltip.Show(caption, [TooltipLine.Of(caption, Vector4.One)], new(100, 100));
        tooltip.Draw(batch, surface.White);
        batch.End();
        Assert.False(recorded);
        output.Append("case=unthemed\ncanvas=").Append(recorded ? 1 : 0)
            .Append("\tmenu=").Append(RecordBits.Four(new(menuBounds.X, menuBounds.Y, menuBounds.Width, menuBounds.Height))).Append('\n');
    }

    private static (string Rows, int Warnings) RecordAfterFailure(Scope? failure)
    {
        using var fixture = new CanvasRecordFixture();
        using var warnings = new RecordedWarnings();
        using var log = new LogManager(new LoggerOptions { Sinks = { warnings }, Synchronous = true });
        using var scene = new CanvasRecordScene(fixture, 0, log.GetLogger("Theme"));
        if (failure is { } scope)
        {
            scene.Record(new("refused", 0, WidgetState.Rest), new StringBuilder(), s =>
                s.Before(80, () => Assert.Throws<InterruptedDraw>(() => Interrupt(s, scope))));
        }
        var recovered = new StringBuilder();
        scene.Record(new(failure?.ToString() ?? "clean", 0, WidgetState.Rest), recovered, s => s.At(100, () =>
        {
            var clip = new ScrollablePanel(Bounds);
            clip.BeginClip(s.Batch);
            ThemeDraw.Box(s.Batch, Bounds, "record.button", WidgetState.Rest);
            ThemeDraw.Text(s.Batch, Bounds, "text", LocalizedText.Raw("Next frame"));
            clip.EndClip(s.Batch);
        }));
        return (recovered.ToString(), warnings.Count);
    }

    private static void Interrupt(CanvasRecordScene scene, Scope scope)
    {
        var list = new ScrollablePanel(Bounds);
        var grid = new SlotGrid(Bounds, 1, 1) { DrawSlotContent = static (_, _, _) => throw new InterruptedDraw() };
        switch (scope)
        {
            case Scope.Box:
                grid.Draw(scene.Batch, scene.White, scene.Font);
                break;
            case Scope.BoxInRegion:
                grid.VisibleBounds = Bounds;
                grid.Draw(scene.Batch, scene.White, scene.Font);
                break;
            case Scope.Clip:
                list.BeginClip(scene.Batch);
                ThemeDraw.Box(scene.Batch, Bounds, "record.button", WidgetState.Rest);
                throw new InterruptedDraw();
            case Scope.Motion:
                Assert.True(scene.Batch.BeginMotion(Bounds, new Vector2(11, 7), .5f));
                grid.Draw(scene.Batch, scene.White, scene.Font);
                break;
            case Scope.UnpairedClose:
                Assert.True(WidgetPaint.TryOpen(scene.Batch, out var paint));
                paint.EndRegion();
                paint.EndWindow();
                Assert.Throws<ArgumentOutOfRangeException>("state", () =>
                    ThemeDraw.Box(scene.Batch, Bounds, "record.button", (WidgetState)42));
                throw new InterruptedDraw();
            case Scope.Window:
            case Scope.Nested:
                var stack = new WindowStack();
                stack.Add(new InterruptedWindow(batch =>
                {
                    if (scope == Scope.Nested) list.BeginClip(batch);
                    grid.Draw(batch, scene.White, scene.Font);
                }));
                stack.Draw(scene.Batch, new Pointer());
                break;
        }
    }

    private enum Scope { Box, BoxInRegion, Clip, Window, Motion, Nested, UnpairedClose }

    private sealed class InterruptedDraw : Exception;

    private sealed class InterruptedWindow(Action<SpriteBatch> draw) : IStackWindow
    {
        public Rect Bounds => ThemeLifecycleRecordTests.Bounds;
        public bool IsOpen => true;
        public void Draw(SpriteBatch batch, Pointer pointer) => draw(batch);
        public void Update(in WindowUpdate update) { }
        public void Close() { }
    }

    private sealed class RecordedWarnings : ILogSink
    {
        private readonly List<LogEntry> _entries = [];

        internal int Count => _entries.Count;
        internal ThemeRefusedException Refusal => Assert.IsType<ThemeRefusedException>(Assert.Single(_entries).Exception);
        internal void Clear() => _entries.Clear();
        public void Emit(in LogEntry entry) => _entries.Add(entry);
        public void Flush() { }
        public void Dispose() { }
    }
}
