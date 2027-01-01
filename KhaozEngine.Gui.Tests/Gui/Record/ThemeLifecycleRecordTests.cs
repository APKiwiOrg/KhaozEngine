using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using KhaozEngine.App;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Gui;

public sealed class ThemeLifecycleRecordTests
{
    private static readonly Rect Bounds = new(20, 21, 220, 87);

    [Fact]
    public void Theme_names_and_scope_recovery_match_the_record()
    {
        var output = new StringBuilder("canvas-lifecycle-v1\n");
        RecordReload(output);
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
        fixture.Theme.WriteTheme(original);
        ReloadAt(2000);
        Record("names-restored", 2001);
        Assert.Equal(number, scene.Theme.Assets.Styles.Style("record.button"));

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
            scene.Theme.PendingPreparation?.GetAwaiter().GetResult();
        }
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
            case Scope.Clip:
                list.BeginClip(scene.Batch);
                ThemeDraw.Box(scene.Batch, Bounds, "record.button", WidgetState.Rest);
                throw new InterruptedDraw();
            case Scope.Motion:
                Assert.True(scene.Batch.BeginMotion(Bounds, new Vector2(11, 7), .5f));
                grid.Draw(scene.Batch, scene.White, scene.Font);
                break;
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

    private enum Scope { Box, Clip, Window, Motion, Nested }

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
        internal void Clear() => _entries.Clear();
        public void Emit(in LogEntry entry) => _entries.Add(entry);
        public void Flush() { }
        public void Dispose() { }
    }
}
