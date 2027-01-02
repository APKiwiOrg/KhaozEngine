using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using KhaozEngine.App;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Styles;
using KhaozEngine.Primitives;
using KhaozEngine.Render2D;
using KhaozEngine.Render2D.Internal;
using KhaozEngine.Windowing;

namespace KhaozEngine.Tests.Gui;

/// <summary>The theme of a window from its first frame to its end, with what it writes to the log.</summary>
internal static class ThemeWindowCases
{
    private sealed class Window : ILogSink
    {
        private readonly LogManager _log;
        private readonly StringBuilder _entries = new();

        internal Window() => _log = new(new LoggerOptions { Sinks = { this }, Synchronous = true });

        internal CanvasRecordFixture Files { get; } = new CanvasRecordFixture().WithDetail().WithNaked().WithTiny();
        internal TreeViewDrawRig Rig { get; } = new();

        internal WindowTheme Open(string theme = ThemeFixture.Main, bool development = true) => new(Rig.Batch, Files.Theme.Library, theme, _log.GetLogger("Theme"), development);

        public void Emit(in LogEntry entry) => _entries.Append(CultureInfo.InvariantCulture, $" [{entry.Level} {(entry.Exception as ThemeRefusedException)?.Reason.ToString() ?? "note"}]");
        public void Flush() { }

        internal string TakeLog()
        {
            string entries = _entries.ToString();
            _entries.Clear();
            return entries;
        }

        internal void Show(StringBuilder output, string name, WindowTheme theme) => output.Append(CultureInfo.InvariantCulture,
            $"{name}\tframe={theme.FrameNumber}\tstarted={theme.Started}\tclock={theme.Clock}\tfactor={theme.Factor},{theme.Assets.Factor}\tsmall={theme.Assets.Styles.Compact}\tsteady={theme.Steady}\tpending={theme.PendingPreparation is not null}\tpasses=")
            .AppendJoin(',', Enum.GetValues<ThemePass>().Select(pass => theme.PassScales.PixelsPerUnit(pass).ToString(CultureInfo.InvariantCulture))).Append("\tline=").Append(theme.Started ? RecordBits.Float(theme.Font("text").LineHeight) : "none").Append("\tfooter=").Append(theme.Started ? RecordBits.Float(theme.Frame().FooterHeight) : "none").Append("\tlog=").Append(TakeLog()).Append('\n');

        void IDisposable.Dispose() { }

        internal void Close()
        {
            _log.Dispose();
            Rig.Dispose();
            Files.Dispose();
        }
    }

    private static void With(Action<Window> use)
    {
        var window = new Window();
        try { use(window); }
        finally { window.Close(); }
    }

    private static void Wait(WindowTheme theme)
    {
        try { theme.PendingPreparation?.GetAwaiter().GetResult(); }
        catch (ThemeRefusedException) { }
    }

    private static void Starts(StringBuilder output) => With(window =>
    {
        SpriteBatch batch = window.Rig.Batch;
        ThemeLibrary library = window.Files.Theme.Library;
        output.Append("refused=").AppendJoin(',', ThemeFileCases.Refused(() => WindowTheme.Attach((SpriteBatch)null!, library, "main")), ThemeFileCases.Refused(() => WindowTheme.Attach((Render2DSurface)null!, library, "main")),
            ThemeFileCases.Refused(() => WindowTheme.Attach(batch, null!, "main")), ThemeFileCases.Refused(() => WindowTheme.Attach(batch, library, null!)), ThemeFileCases.Refused(() => WindowTheme.Attach(batch, library, "nobody"))).Append('\n');
        using (GpuRecording.Open(batch.Device, window.Rig.CommandList, "test")) output.Append("while recording=").Append(ThemeFileCases.Refused(() => WindowTheme.Attach(batch, library, "main"))).Append('\n');
        WindowTheme theme = window.Open();
        window.Show(output, "opened", theme);
        output.Append("second=").Append(ThemeFileCases.Refused(() => window.Open())).Append("\tsize=").Append(theme.PlayerSize.ToString(CultureInfo.InvariantCulture)).Append('\n');
        foreach (float size in (float[])[0, -1, float.NaN, float.PositiveInfinity, .5f]) output.Append(CultureInfo.InvariantCulture, $"size {size}=").Append(ThemeFileCases.Refused(() => theme.PlayerSize = size)).Append('\n');
        theme.PlayerSize = 1;
        foreach (double time in (double[])[-1, double.NaN, double.PositiveInfinity, 0]) output.Append(CultureInfo.InvariantCulture, $"time {time}=").Append(ThemeFileCases.Refused(() => theme.BeginFrame(1920, 1080, time))).Append('\n');
        window.Show(output, "first frame", theme);
        using (GpuRecording.Open(batch.Device, window.Rig.CommandList, "test")) output.Append("while recording=").AppendJoin(',', ThemeFileCases.Refused(() => theme.BeginFrame(1920, 1080, 5)), ThemeFileCases.Refused(theme.Dispose)).Append('\n');
        theme.BeginFrame(1920, 1080, 10, 1.5f);
        window.Show(output, "units", theme);
        theme.BeginFrame(1280, 720, 20, 2);
        window.Show(output, "small window", theme);
        ((IFrameTheme)theme).Prepare(1400, 1900, 30, 1.25f, 2, 3);
        window.Show(output, "three scales", theme);
        ((IFrameTheme)theme).Prepare(3000, 1080, 35, 1.25f, 2, 3);
        window.Show(output, "a wide and low window", theme);
        theme.BeginFrame(1920, 1080, 1, 40, steady: true, new(1, 2));
        window.Show(output, "less motion", theme);
        foreach (string style in (string[])["window", "box", "toast", "steps.bare"])
        foreach (bool steady in (bool[])[true, false])
        {
            theme.BeginFrame(1920, 1080, 1, 50, steady);
            ThemeSteps steps = theme.Steps(style);
            ThemeMotion motion = default;
            motion.Advance(true, 0, steps);
            output.Append(CultureInfo.InvariantCulture, $"steps={style},{steady}\t{steps.Enabled},{steps.Come},{steps.From.X},{steps.From.Y},{steps.Go},{steps.Stay},{steps.Flare}\t{theme.MotionOffset(motion).X},{theme.MotionOffset(motion).Y}\n");
        }
        theme.BeginFrame(1920, 1080, 1, 50, steady: false);
        ThemeMotion open = default;
        open.Advance(true, 50, theme.Steps("window"));
        foreach (bool steady in (bool[])[false, true])
        {
            theme.BeginFrame(1920, 1080, 1, 50, steady);
            output.Append(CultureInfo.InvariantCulture, $"half open={theme.MotionOffset(open).X},{theme.MotionOffset(open).Y}\n");
        }
        theme.SteadyGlow = true;
        theme.ReduceMotion = true;
        theme.BeginFrame(new Frame(), 60, 1.75f);
        window.Show(output, "glow held", theme);
        SpriteFont font = theme.Font("text"), part = theme.PartFont("box", ThemePass.Default);
        output.Append("fonts=").Append(RecordBits.Float(font.LineHeight)).Append(',').Append(ReferenceEquals(font, theme.Font("text"))).Append(',').Append(ReferenceEquals(part, theme.PartFont("box", ThemePass.Default))).Append(',').Append(ReferenceEquals(part, theme.PartFont("box", ThemePass.Default, state: StyleState.Hover))).Append('\n');
        theme.Dispose();
        theme.Dispose();
        output.Append("ended=").AppendJoin(',', theme.IsDisposed, theme.Started, batch.FrameTheme is null, ThemeFileCases.Refused(() => theme.BeginFrame(1920, 1080, 70)), ThemeFileCases.Refused(() => theme.Font("text")), ThemeFileCases.Refused(() => theme.PartFont("box", ThemePass.Default)),
            ThemeFileCases.Refused(() => _ = font.LineHeight), ThemeFileCases.Refused(() => theme.Assets.ApplyReady())).Append('\n');
        WindowTheme next = window.Open("naked", development: false);
        window.Show(output, "another theme", next);
        next.Dispose();
    });

    private static void Sizes(StringBuilder output) => With(window =>
    {
        foreach (string name in (string[])["main", "naked", "detail", "tiny"])
        {
            WindowTheme theme = window.Open(name, development: false);
            foreach (var (width, height) in new[] { (1920, 1080), (1919, 1080), (2560, 1440), (2560, 1440), (1920, 1080), (3840, 2160), (3840, 2160) })
            foreach (double time in (double[])[10, 20])
            {
                theme.BeginFrame(width, height, time);
                window.Show(output, FormattableString.Invariant($"{name} {width}x{height}"), theme);
                Wait(theme);
            }
            foreach (int width in (int[])[2560, 3200, 2560]) theme.BeginFrame(width, width * 9 / 16, 30);
            for (int i = 0; i < 4; i++)
            {
                Wait(theme);
                theme.BeginFrame(2560, 1440, 40);
            }
            window.Show(output, "sizes in quick succession", theme);
            foreach (string style in (string[])["window", "odd", "nothing"])
            {
                PanelFrameMetrics frame = theme.Frame(style);
                output.Append("frame=").Append(style).Append('\t').Append(frame.Insets is { } pad ? RecordBits.Four(pad) : "none").Append('\t')
                    .Append(RecordBits.Four(new(frame.TitleHeight, frame.CloseSize, frame.FooterHeight, frame.TextPad))).Append('\n');
            }
            theme.Dispose();
        }
        WindowTheme small = window.Open("naked", development: false);
        window.Files.Theme.WriteTheme(ThemeFixture.SmallNode(), "naked");
        small.Dispose();
        window.Files.Theme.WriteFile("plain.ttf", DefaultFont.Bytes, "naked");
        WindowTheme bare = window.Open("naked", development: false);
        bare.BeginFrame(2560, 1440, 0);
        window.Show(output, "no pictures", bare);
        bare.Dispose();
    });

    private static void Checks(StringBuilder output) => With(window =>
    {
        string path = Path.Combine(window.Files.Theme.Folder(), "theme.json"), whole = File.ReadAllText(path);
        var written = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        void Write(string text)
        {
            File.WriteAllText(path, text);
            File.SetLastWriteTimeUtc(path, written = written.AddSeconds(5));
        }
        foreach (bool development in (bool[])[true, false])
        {
            WindowTheme theme = window.Open(development: development);
            void Frame(double time, int width = 1920, int height = 1080, bool wait = true)
            {
                theme.BeginFrame(width, height, time);
                window.Show(output, FormattableString.Invariant($"{development} {time}"), theme);
                if (wait) Wait(theme);
            }
            Frame(5);
            Write(whole.Replace("#fcf2d2", "#fcf2d3", StringComparison.Ordinal));
            foreach (double time in (double[])[1004, 1005, 1006, 2004.5, 2005, 2006]) Frame(time);
            foreach (string wrong in (string[])["{", "{", whole.Replace("\"gap\": 5", "\"gap\": -5", StringComparison.Ordinal), whole.Replace("\"gap\": 5", "\"gap\": -6", StringComparison.Ordinal), whole.Replace("\"gap\": 5", "\"gap\": true", StringComparison.Ordinal)])
            {
                Write(wrong);
                Frame(theme.Clock + 1000);
                Frame(theme.Clock + 1);
            }
            Write(whole);
            Frame(theme.Clock + 1000);
            Frame(theme.Clock + 1);
            Write("{");
            Frame(theme.Clock + 1000);
            Frame(theme.Clock + 1);
            Write(whole);
            Frame(theme.Clock + 1000);
            Frame(theme.Clock + 1, 2560, 1440);
            Frame(theme.Clock + 1, 2560, 1440);
            foreach (string text in (string[])["{", whole, "{", whole])
            {
                Write(text);
                Frame(theme.Clock + 1000, 2560, 1440);
                Frame(theme.Clock + 1, 2560, 1440);
            }
            Write(whole.Replace("#fcf2d2", "#fcf2d4", StringComparison.Ordinal));
            Frame(theme.Clock + 1000, 2560, 1440);
            Frame(theme.Clock + 1, 3840, 2160, wait: false);
            Wait(theme);
            Frame(theme.Clock + 1, 3840, 2160);
            Frame(theme.Clock + 1, 3840, 2160);
            Write(whole);
            theme.Dispose();
            window.TakeLog();
        }
    });

    private static void Scopes(StringBuilder output)
    {
        (string Name, Action<SpriteBatch, WidgetPaint> Draw)[] mistakes =
        [
            ("a region that nobody opened", (_, paint) => paint.EndRegion()), ("a window that nobody opened", (_, paint) => paint.EndWindow()), ("a clip that nobody opened", (_, paint) => paint.EndClip()), ("nothing wrong", (_, _) => { }),
            ("a clip open in a region", (_, paint) => { paint.BeginRegion(new(10, 10, 90, 90)); paint.BeginClip(new(20, 20, 50, 50)); paint.EndRegion(); }), ("a clip open in a window", (_, paint) => { paint.BeginWindow(new(10, 10, 90, 90)); paint.BeginClip(new(20, 20, 50, 50)); paint.EndWindow(); }),
            ("a scissor open in a window", (batch, paint) => { paint.BeginWindow(new(10, 10, 90, 90)); batch.SetScissor(new Rect(20, 20, 50, 50)); paint.EndWindow(); }),
            ("a clip closed in a region", (_, paint) => { paint.BeginRegion(new(10, 10, 90, 90)); paint.EndClip(); paint.EndRegion(); }),
            ("a region in a window", (_, paint) => { paint.BeginWindow(new(10, 10, 90, 90)); paint.BeginRegion(new(20, 20, 50, 50)); paint.EndRegion(); paint.EndWindow(); }), ("a region open in a window", (_, paint) => { paint.BeginWindow(new(10, 10, 90, 90)); paint.BeginRegion(new(20, 20, 50, 50)); paint.EndWindow(); }),
            ("a window open at the end", (_, paint) => paint.BeginWindow(new(10, 10, 90, 90))), ("a clip open at the end", (_, paint) => paint.BeginClip(new(10, 10, 90, 90))),
            ("a clip closed twice in a window", (_, paint) => { paint.BeginClip(new(10, 10, 90, 90)); paint.BeginWindow(new(10, 10, 90, 90)); paint.EndClip(); paint.EndWindow(); paint.EndClip(); }),
        ];
        using var fixture = new CanvasRecordFixture().WithDetail();
        foreach (var (name, draw) in mistakes)
        {
            using var sink = new Counted();
            using var log = new LogManager(new LoggerOptions { Sinks = { sink }, Synchronous = true });
            using var scene = new CanvasRecordScene(fixture, 0, log.GetLogger("Theme"), theme: CanvasRecordFixture.Detail);
            WidgetPart part = default;
            void Mark(WidgetPaint paint, float x)
            {
                paint.End(paint.Begin(new(x, 30, 24, 16), "glow.part", StyleState.Rest, ref part));
                scene.Batch.Draw(scene.Gear, new Rect(x, 60, 24, 16), Color.White);
                paint.ResumeAfterSprites();
            }
            scene.Record(new("scope/" + name, 0, WidgetState.Rest), output, s =>
            {
                foreach (double time in (double[])[10, 20])
                {
                    string refused = "";
                    s.At(time, () =>
                    {
                        WidgetPaint.TryOpen(s.Batch, out var paint);
                        Mark(paint, 25);
                        if (time < 20) refused = ThemeFileCases.Refused(() => draw(s.Batch, paint));
                        Mark(paint, 65);
                    });
                    output.Append("refused=").Append(refused).Append("\tlog=").Append(sink.Count).Append('\n');
                }
            });
        }
    }

    private sealed class Counted : ILogSink
    {
        internal int Count { get; private set; }
        public void Emit(in LogEntry entry) => Count++;
        public void Flush() { }
        public void Dispose() { }
    }

    private static void FirstNote(StringBuilder output) => With(window =>
    {
        using WindowTheme theme = window.Open("detail");
        using var target = new TreeViewDrawRig.Framebuffer(1920, 1080);
        window.Rig.CommandList.SetFramebuffer(target);
        var rows = new CanvasRowRecord(new CanvasRecordNames(theme), shortForm: true);
        SpriteBatch batch = window.Rig.Batch;
        batch.CanvasRecorder = written => rows.Group(output, written);
        var note = new Tooltip(theme.Font("text"), theme.Font("text")) { Viewport = new(700, 500) };
        note.Show(LocalizedText.Raw("Iron"), [], new(60, 70));
        foreach (double time in (double[])[0, 40])
        {
            theme.BeginFrame(1920, 1080, time);
            window.Rig.CommandList.Begin();
            batch.NewFrame(window.Rig.CommandList, 1920, 1080);
            batch.Begin(SamplerMode.Linear);
            note.Draw(batch, window.Rig.White);
            batch.End();
        }
    });

    private static void HighCross(StringBuilder output) => With(window =>
    {
        window.Files.Theme.WriteSmall(ThemeFixture.Main, json =>
        {
            ThemeFixture.Set(json, "styles/window.title", """{"pad":[1,2,3,4]}""");
            ThemeFixture.Set(json, "styles/window.close", """{"min":[30,26]}""");
        });
        window.Files.Theme.WriteRenderableFont();
        using WindowTheme theme = window.Open();
        theme.BeginFrame(1920, 1080, 0);
        PanelFrameMetrics frame = theme.Frame();
        output.Append("frame=").Append(RecordBits.Four(new(frame.TitleHeight, frame.CloseSize, frame.FooterHeight, frame.TextPad))).Append('\n');
    });

    /// <summary>The window gets another size while the device takes no picture, while the theme has a mistake, and before its theme gets its first picture.</summary>
    private static void Together(StringBuilder output) => With(window =>
    {
        WindowTheme theme = window.Open();
        void Frame(string name, double time, int width)
        {
            theme.BeginFrame(width, width * 9 / 16, time);
            window.Show(output, name, theme);
            Wait(theme);
        }
        Frame("first", 0, 1920);
        window.Rig.RefuseTextureUpload = true;
        Frame("larger", 10, 2560);
        Frame("no picture is taken", 20, 2560);
        window.Rig.RefuseTextureUpload = false;
        foreach (double time in (double[])[30, 40, 50]) Frame("pictures could be taken", time, 2560);
        window.Files.Theme.WriteFile("theme.json", "{"u8);
        foreach (double time in (double[])[1100, 1101, 1102]) Frame("larger and a mistake", time, 3200);
        foreach (double time in (double[])[2200, 2201]) Frame("the same mistake", time, 3200);
        foreach (double time in (double[])[2300, 2301, 3400, 3401]) Frame("another size and the same mistake", time, 3840);
        theme.Dispose();

        window.Files.Theme.WriteSmall(ThemeFixture.Main, _ => { });
        window.Files.Theme.WriteRenderableFont();
        window.Files.Theme.WriteFile("stamp.png", File.ReadAllBytes(Path.Combine(window.Files.Theme.Folder("detail"), "stamp.png")));
        theme = window.Open();
        Frame("without a picture", 0, 2560);
        JsonObject pictured = ThemeFixture.SmallNode();
        ThemeFixture.Set(pictured, "pictures/a", """{"file":"stamp.png","density":1}""");
        window.Files.Theme.WriteTheme(pictured);
        foreach (double time in (double[])[1100, 1101]) Frame("with its first picture", time, 2560);
        theme.Dispose();
    });

    internal static IEnumerable<(string, Action<StringBuilder>)> All =>
        [("the first frames of a window theme and its end", Starts), ("sizes of the window", Sizes), ("checks of the files and the log", Checks), ("scopes closed out of order", Scopes), ("a window and its theme that change together", Together), ("a note in the first frame of a window", FirstNote), ("a window whose cross is higher than its title", HighCross)];
}
