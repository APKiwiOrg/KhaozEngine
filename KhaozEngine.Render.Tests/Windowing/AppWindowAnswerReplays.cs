using System;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowReplayTests
{
    [NativeTheory]
    [InlineData("answer-frame-at-once")]
    [InlineData("answer-frame-first")]
    [InlineData("answer-frame-in-turns")]
    [InlineData("answer-frame-size-refused")]
    [InlineData("answer-frame-cut")]
    [InlineData("answer-frame-untold")]
    [InlineData("answer-frame-exclusive")]
    [InlineData("answer-frame-exclusive-untold")]
    [InlineData("answer-frame-stalled")]
    [InlineData("answer-frame-dragged")]
    [InlineData("answer-moved-beside")]
    [InlineData("answer-moved-beside-untold")]
    [InlineData("answer-cut-at-once")]
    [InlineData("answer-zoomed-by-its-frame")]
    [InlineData("answer-fitted")]
    public Task Native_window_system_gets_time_to_answer(string scenario) => Run(scenario);
}

public sealed partial class AppWindowDisposalTests
{
    internal static void ReplayAnswer(string scenario)
    {
        switch (scenario)
        {
            case "answer-moved-beside": ReplayMoveBesideItsPlace(tellsFrame: true); break;
            case "answer-moved-beside-untold": ReplayMoveBesideItsPlace(tellsFrame: false); break;
            case "answer-cut-at-once": ReplayCutSize(); break;
            case "answer-zoomed-by-its-frame": ReplayZoomedByItsFrame(); break;
            case "answer-fitted": ReplayFittedSize(); break;
            default: ReplayFrameOnTheWayBack(scenario); break;
        }
    }

    // SDL places an X11 window by the frame it knows, and the window manager can take turns to give it back.
    static void ReplayFrameOnTheWayBack(string scenario)
    {
        using var window = CreateWindow("frame replay", kind: GpuWindowKind.X11);
        uint id = Open(window, "frame replay", WindowManagerReply.Answers);
        ReportExitFirst();
        bool tells = !scenario.EndsWith("untold", StringComparison.Ordinal);
        bool refused = scenario == "answer-frame-size-refused";
        var mode = scenario is "answer-frame-exclusive" or "answer-frame-exclusive-untold" or "answer-frame-stalled" or "answer-frame-dragged"
            ? WindowMode.ExclusiveFullscreen : WindowMode.BorderlessFullscreen;
        // A desktop at 200 percent has panels and a title bar that are 222 pixels high together.
        if (scenario == "answer-frame-cut") CutHeight(window.Monitors[0].Height - 222);
        AnswerInTurns(tellsFrame: tells);
        var (besideX, besideY) = tells ? (0, 0) : (4, 30);
        foreach (var (x, y) in new[] { (200, 150), (60, 40), (4, 30) })
        {
            Drag(window, id, (x, y, 400, 300));
            var back = (X: x + besideX, Y: y + besideY, Width: 400, Height: 300);
            for (int trip = 0; trip < 4; trip++)
            {
                bool dragged = scenario == "answer-frame-dragged" && trip == 0;
                if (dragged) back = (320, 90, 400, 300);
                Trip(dragged);
                if (refused) break;
                AssertBounds(back, window);
                AssertReports(WindowMode.Windowed, back, window);
            }
            if (refused)
            {
                Assert.Equal((x, y), (window.WindowX, window.WindowY));
                back = (x, y, window.WindowWidth, window.WindowHeight);
                AssertReports(WindowMode.Windowed, back, window);
            }

            // However long the window has been quiet, a small drag and a resize are the player's.
            Turns(window, 50);
            foreach (var step in new[] { (40, 30, 0, 0), (0, 0, -30, -20) })
            {
                back = (back.X + step.Item1, back.Y + step.Item2, back.Width + step.Item3, back.Height + step.Item4);
                RestoreCompositorBounds(id, back.X, back.Y, back.Width, back.Height);
                Answer(turns: 21);
                AssertBounds(back, window);
                AssertReports(WindowMode.Windowed, back, window);
            }
        }

        void Trip(bool dragged)
        {
            AnswerInTurns(tellsFrame: tells);
            window.WindowMode = mode;
            AnswerRequests(id);
            window.ServiceWindow();
            AssertCovers(window.Monitors[0], window);

            AnswerInTurns(takesSize: !refused, tellsFrame: tells);
            window.WindowMode = WindowMode.Windowed;
            if (scenario == "answer-frame-stalled") Turns(window, 1, milliseconds: 1000);
            if (scenario is "answer-frame-at-once" or "answer-frame-untold") AnswerRequests(id);
            if (scenario == "answer-frame-first")
            {
                Assert.True(AnswerNext(id));
                window.ServiceWindow();
                AnswerRequests(id);
            }
            if (dragged)
            {
                Answer(turns: 11);
                // The window has been asked again, and the player drags it before that is answered for good.
                RestoreCompositorBounds(id, 320, 90, 400, 300);
            }
            Answer(turns: 21);
        }

        void Answer(int turns)
        {
            for (int turn = 0; turn < turns; turn++)
            {
                AnswerNext(id);
                Turns(window, 1);
            }
        }
    }

    // A position set at launch reaches a window whose frame SDL does not know yet.
    static void ReplayMoveBesideItsPlace(bool tellsFrame)
    {
        using var window = CreateWindow("move replay", kind: GpuWindowKind.X11);
        uint id = Open(window, "move replay", WindowManagerReply.Answers);
        AnswerInTurns(tellsFrame: false);
        window.Resize(400, 300);
        window.MoveTo(200, 150);
        AnswerRequests(id);
        AssertBounds((204, 180, 400, 300), window);
        AssertReports(WindowMode.Windowed, (200, 150, 400, 300), window);

        AnswerInTurns(tellsFrame: tellsFrame);
        AnswerRequests(id);
        Turns(window, 10);
        AnswerRequests(id);
        var placed = tellsFrame ? (200, 150, 400, 300) : (204, 180, 400, 300);
        // Told now, SDL would hit the place, but nobody asks a third time.
        AnswerInTurns(tellsFrame: true);
        for (int turn = 0; turn < 30; turn++)
        {
            Turns(window, 1);
            AnswerRequests(id);
        }
        AssertBounds(placed, window);
        AssertReports(WindowMode.Windowed, placed, window);
    }

    // The menu bar leaves less room than the size asked for, and macOS cuts it in the same call.
    static void ReplayCutSize()
    {
        using var window = CreateWindow("cut replay", kind: GpuWindowKind.Cocoa);
        uint id = Open(window, "cut replay", WindowManagerReply.Answers);
        int room = window.Monitors[0].Height - 65;
        CutHeight(room);
        window.MoveTo(10, 40);
        window.WindowMode = WindowMode.BorderlessFullscreen;
        window.Resize(1000, room + 60);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds((10, 40, 1000, room), window);
        AssertReports(WindowMode.Windowed, (10, 40, 1000, room), window);
        RestoreCompositorBounds(id, 10, 40, 980, room - 20);
        window.ServiceWindow();
        AssertReports(WindowMode.Windowed, (10, 40, 980, room - 20), window);
    }

    // AppKit calls a window zoomed when it gets its frame back at the size of its display, and SDL then drops the bounds.
    static void ReplayZoomedByItsFrame()
    {
        using var window = CreateWindow("zoomed replay", kind: GpuWindowKind.Cocoa);
        Open(window, "zoomed replay", WindowManagerReply.Answers);
        ZoomWhenFramed();
        window.Resize(400, 300);
        window.MoveTo(60, 40);
        window.WindowMode = WindowMode.BorderlessFullscreen;
        AssertCovers(window.Monitors[0], window);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds((60, 40, 400, 300), window);
        Assert.Equal(HostWindowState.Normal, window.HostState.State);
        // Bounds asked for during borderless are the ones it returns to.
        window.WindowMode = WindowMode.BorderlessFullscreen;
        window.Resize(500, 350);
        window.MoveTo(90, 70);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds((90, 70, 500, 350), window);
        AssertReports(WindowMode.Windowed, (90, 70, 500, 350), window);
    }

    // The size of a fitted window is asked for while it is being created, and X11 answers that later too.
    static void ReplayFittedSize()
    {
        using var first = CreateWindow("first replay", kind: GpuWindowKind.X11);
        HoldBounds(Open(first, "first replay", WindowManagerReply.Answers));
        using var window = CreateWindow("fitted replay", kind: GpuWindowKind.X11, fit: (0.5f, 4));
        Assert.Equal((64, 48), (window.WindowWidth, window.WindowHeight));
        var fitted = window.CurrentDisplay;
        Assert.Equal((256, 192), (fitted.Width, fitted.Height));
    }
}
