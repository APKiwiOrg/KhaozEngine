using System;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowDisposalTests
{
    [NativeTheory]
    [InlineData("bounds-borderless")]
    [InlineData("bounds-exclusive")]
    [InlineData("bounds-system")]
    [InlineData("bounds-saved")]
    [InlineData("bounds-reported-centre")]
    [InlineData("bounds-maximized")]
    [InlineData("bounds-maximized-elsewhere")]
    [InlineData("bounds-other-scale")]
    [InlineData("bounds-request-beside-mode")]
    [InlineData("bounds-request-on-the-way-back")]
    [InlineData("bounds-granted-elsewhere")]
    [InlineData("bounds-system-on-the-way-back")]
    [InlineData("bounds-exclusive-to-borderless")]
    [InlineData("bounds-old-snapshot")]
    [InlineData("bounds-maximized-late")]
    [InlineData("bounds-maximized-late-by-system")]
    [InlineData("bounds-maximized-after-the-answer")]
    [InlineData("bounds-maximized-again")]
    [InlineData("bounds-maximized-after-a-request")]
    [InlineData("bounds-restored-late")]
    [InlineData("bounds-wayland")]
    [InlineData("bounds-frame-at-once")]
    [InlineData("bounds-frame-first")]
    [InlineData("bounds-frame-in-turns")]
    [InlineData("bounds-frame-size-refused")]
    [InlineData("bounds-held-mode")]
    [InlineData("bounds-held-repeated")]
    [InlineData("bounds-held-size")]
    [InlineData("bounds-held-place")]
    [InlineData("bounds-held-monitor")]
    [InlineData("bounds-held-minimized")]
    [InlineData("bounds-held-again")]
    [InlineData("bounds-held-refused")]
    [InlineData("bounds-held-refused-earlier")]
    [InlineData("bounds-exclusive-unrestored")]
    [InlineData("bounds-gone-borderless")]
    [InlineData("bounds-gone-exclusive")]
    [InlineData("bounds-gone-system")]
    [InlineData("bounds-gone-asked")]
    [InlineData("bounds-gone-asked-system")]
    [InlineData("bounds-gone-minimized")]
    [InlineData("bounds-gone-repeated")]
    [InlineData("bounds-gone-put-back")]
    [InlineData("bounds-gone-put-back-asked")]
    [InlineData("bounds-gone-maximized")]
    [InlineData("bounds-gone-maximized-asked")]
    [InlineData("bounds-off-screen")]
    public Task Native_window_keeps_the_windowed_bounds_it_last_had(string scenario) => Run(scenario);

    internal static void ReplayWindowedBounds(string scenario)
    {
        if (scenario == "bounds-saved")
        {
            ReplaySavedBounds();
            return;
        }
        if (scenario == "bounds-other-scale")
        {
            ReplayBoundsOnAnotherScale();
            return;
        }

        if (scenario.StartsWith("bounds-frame-", StringComparison.Ordinal))
        {
            ReplayFrameOnTheWayBack(scenario);
            return;
        }
        if (scenario.StartsWith("bounds-held-", StringComparison.Ordinal) || scenario == "bounds-exclusive-unrestored")
        {
            ReplayHeldPlan(scenario);
            return;
        }
        if (scenario.StartsWith("bounds-gone-put-back", StringComparison.Ordinal) ||
            scenario.StartsWith("bounds-gone-maximized", StringComparison.Ordinal))
        {
            ReplayMaximizedOnAGoneDisplay(scenario);
            return;
        }
        if (scenario.StartsWith("bounds-gone-", StringComparison.Ordinal))
        {
            ReplayGoneDisplay(scenario);
            return;
        }
        if (scenario == "bounds-off-screen")
        {
            ReplayOffScreen();
            return;
        }

        using var window = CreateWindow("bounds replay", kind: scenario == "bounds-wayland" ? GpuWindowKind.Wayland : default);
        uint id = Open(window, "bounds replay", scenario == "bounds-restored-late" ? WindowManagerReply.AnswersLate : WindowManagerReply.Answers);
        var monitors = window.Monitors;
        var placed = (X: 60, Y: 40, Width: 400, Height: 300);
        Leaves(placed);

        switch (scenario)
        {
            case "bounds-borderless":
            case "bounds-exclusive":
            case "bounds-system":
                // A game sets the saved position at boot, and what the player does after it counts.
                window.MoveTo(90, 70);
                ReportExitFirst();
                foreach (var left in new[] { (200, 150, 400, 300), (200, 150, 500, 350), (110, 80, 640, 400) })
                    foreach (bool bySystem in new[] { false, true })
                    {
                        Leaves(left);
                        var mode = Enter(window, id, scenario);
                        AssertCovers(monitors[0], window);
                        AssertReports(mode, left, window);

                        if (bySystem && mode == WindowMode.ExclusiveFullscreen)
                        {
                            LeaveSystemFullscreen(id);
                            window.ServiceWindow();
                        }
                        else window.WindowMode = WindowMode.Windowed;
                        AssertReports(WindowMode.Windowed, left, window);
                        AnswerRequests(id);
                        window.ServiceWindow();
                        AssertBounds(left, window);
                        AssertReports(WindowMode.Windowed, left, window);
                    }
                break;
            case "bounds-reported-centre":
                foreach (var mode in new[] { WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen })
                {
                    window.WindowMode = mode;
                    window.MoveToMonitor(1);
                    var (x, y) = WindowPlacement.CenterOn(monitors[1], placed.Width, placed.Height);
                    var centre = (x, y, placed.Width, placed.Height);
                    AssertReports(mode, centre, window);
                    window.Resize(500, 350);
                    window.MoveTo(200, 150);
                    AssertReports(mode, (200, 150, 500, 350), window);
                    window.WindowMode = WindowMode.Windowed;
                    AssertBounds((200, 150, 500, 350), window);
                    Leaves(placed);
                }
                break;
            case "bounds-maximized":
                Maximize(id);
                window.ServiceWindow();
                var maximized = (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight);
                AssertReports(WindowMode.Windowed, maximized, window);
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30 });
                Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                foreach (string entry in new[] { "bounds-borderless", "bounds-exclusive", "bounds-system" })
                {
                    if (entry == "bounds-system") ReportExitFirst();
                    AssertReports(Enter(window, id, entry), placed, window);
                    window.WindowMode = WindowMode.Windowed;
                    AnswerRequests(id);
                    window.ServiceWindow();
                    AnswerRequests(id);
                    AssertBounds(placed, window);
                    if (window.HostState.State != HostWindowState.Maximized) Maximize(id);
                    window.ServiceWindow();
                }
                break;
            case "bounds-maximized-elsewhere":
                // Dragged to the top edge of another display between two turns, the window shows its new bounds only once restored.
                ReportExitFirst();
                PutBackAtOnce();
                foreach (var (mode, left) in new[]
                {
                    (WindowMode.BorderlessFullscreen, (monitors[1].X + 60, 40, 400, 300)),
                    (WindowMode.ExclusiveFullscreen, (110, 80, 640, 400)),
                })
                {
                    RestoreCompositorBounds(id, left.Item1, left.Item2, left.Item3, left.Item4);
                    Maximize(id);
                    window.WindowMode = mode;
                    window.WindowMode = WindowMode.Windowed;
                    AssertBounds(left, window);
                }
                break;
            case "bounds-request-beside-mode":
                foreach (var mode in new[] { WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen })
                {
                    HoldBounds(id);
                    window.MoveTo(200, 150);
                    window.Resize(500, 350);
                    window.WindowMode = mode;
                    AssertReports(mode, (200, 150, 500, 350), window);
                    AnswerRequests(id);
                    window.ServiceWindow();
                    window.WindowMode = WindowMode.Windowed;
                    AssertBounds((200, 150, 500, 350), window);
                    window.ServiceWindow();
                    Leaves(placed);
                }
                break;
            case "bounds-request-on-the-way-back":
                window.WindowMode = WindowMode.BorderlessFullscreen;
                HoldBounds(id);
                window.WindowMode = WindowMode.Windowed;
                // The window still shows this size, but it is about to lose it.
                window.Resize(monitors[0].Width, monitors[0].Height);
                window.ServiceWindow();
                AnswerRequests(id);
                AssertBounds((placed.X, placed.Y, monitors[0].Width, monitors[0].Height), window);
                Leaves((80, 60, 500, 350));
                HoldBounds(id);
                window.MoveTo(5000, 5000);
                window.EnsureVisible();
                AnswerRequests(id);
                var (seenX, seenY) = WindowPlacement.ClampVisible(5000, 5000, 500, 350, monitors);
                AssertBounds((seenX, seenY, 500, 350), window);
                break;
            case "bounds-granted-elsewhere":
                // The panel holds the window lower than the game asked.
                window.MoveTo(200, 10);
                AssertReports(WindowMode.Windowed, (200, 32, placed.Width, placed.Height), window);
                ReturnsThroughBorderless(window, (200, 32, placed.Width, placed.Height));
                // So does the system at the end of its fullscreen, even when the game reads the bounds before a turn has seen it.
                Fullscreen(id, true);
                window.ServiceWindow();
                Fullscreen(id, false);
                RestoreCompositorBounds(id, 57, 73, 417, 283);
                _ = window.CurrentDisplay;
                window.ServiceWindow();
                AssertReports(WindowMode.Windowed, (57, 73, 417, 283), window);
                break;
            case "bounds-system-on-the-way-back":
                ReportExitFirst();
                window.WindowMode = WindowMode.BorderlessFullscreen;
                HoldBounds(id);
                window.WindowMode = WindowMode.Windowed;
                EnterSystemFullscreen(id);
                window.ServiceWindow();
                LeaveSystemFullscreen(id);
                window.ServiceWindow();
                AnswerRequests(id);
                window.ServiceWindow();
                AssertBounds(placed, window);
                break;
            case "bounds-exclusive-to-borderless":
                ReportExitFirst();
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                window.WindowMode = WindowMode.BorderlessFullscreen;
                AssertReports(WindowMode.BorderlessFullscreen, placed, window);
                AnswerRequests(id);
                window.ServiceWindow();
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(placed, window);
                break;
            case "bounds-old-snapshot":
                // Older versions saved the bounds of the display.
                foreach (var mode in new[] { WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen })
                {
                    Leaves(placed);
                    window.WindowMode = mode;
                    window.ApplyDisplay(new DisplaySettings(PresentMode.Immediate, 0, mode,
                        monitors[0].Width, monitors[0].Height, monitors[0].X, monitors[0].Y));
                    AssertReports(mode, placed, window);
                    window.WindowMode = WindowMode.Windowed;
                    window.ServiceWindow();
                    Leaves((200, 150, 500, 350));
                    ReturnsThroughBorderless(window, (200, 150, 500, 350));
                }
                break;
            case "bounds-maximized-late":
                foreach (var mode in new[] { WindowMode.BorderlessFullscreen, WindowMode.Windowed })
                {
                    Maximize(id);
                    Minimized(id, true);
                    window.WindowMode = mode;
                    window.Resize(500, 350);
                    window.MoveTo(200, 150);
                    // The first turn after the return shows a normal window, and the second a maximized one.
                    HoldMaximized(id);
                    Minimized(id, false);
                    window.ServiceWindow();
                    AnswerRequests(id);
                    Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                    window.ServiceWindow();
                    Assert.Equal(mode, window.WindowMode);
                    if (mode == WindowMode.BorderlessFullscreen) AssertCovers(monitors[0], window);
                    window.WindowMode = WindowMode.Windowed;
                    AssertBounds((200, 150, 500, 350), window);

                    // Maximized by the player, the window stays so.
                    window.ServiceWindow();
                    Maximize(id);
                    window.ServiceWindow();
                    window.ServiceWindow();
                    Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                    window.MoveTo(placed.X, placed.Y);
                    window.Resize(placed.Width, placed.Height);
                    window.ServiceWindow();
                }
                break;
            case "bounds-maximized-late-by-system":
                ReportExitFirst();
                Maximize(id);
                window.ServiceWindow();
                EnterSystemFullscreen(id);
                window.ServiceWindow();
                window.Resize(500, 350);
                window.MoveTo(200, 150);
                LeaveSystemFullscreen(id);
                window.ServiceWindow();
                AnswerRequests(id);
                Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                window.ServiceWindow();
                AssertBounds((200, 150, 500, 350), window);
                break;
            case "bounds-maximized-after-the-answer":
                // The window manager has answered, so the window is the player's to maximize.
                Minimized(id, true);
                window.MoveTo(200, 150);
                HoldBounds(id);
                Minimized(id, false);
                window.ServiceWindow();
                AnswerRequests(id);
                window.ServiceWindow();
                AssertBounds((200, 150, placed.Width, placed.Height), window);
                Maximize(id);
                window.ServiceWindow();
                Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                break;
            case "bounds-maximized-again":
                // A window manager that maximizes the window whatever it is asked has the last word.
                Maximize(id);
                Minimized(id, true);
                window.MoveTo(200, 150);
                Minimized(id, false);
                for (int turn = 0; turn < 2; turn++)
                {
                    HoldMaximized(id);
                    window.ServiceWindow();
                    AnswerRequests(id);
                }
                window.ServiceWindow();
                Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                break;
            case "bounds-maximized-after-a-request":
                // The window touches the panel and is in the centre, so nothing here moves it and nothing ever answers the plan.
                var held = (X: (monitors[0].Width - 400) / 2, Y: 32, Width: 400, Height: monitors[0].Height - 64);
                foreach (var request in new Action[]
                {
                    () => window.MoveTo(held.X, 10),
                    () => window.Resize(held.Width, held.Height),
                    () => window.ApplyDisplay(window.CurrentDisplay with { Y = 12 }),
                    () => window.MoveToMonitor(0),
                    () =>
                    {
                        DeferFullscreenEntry(false);
                        FollowWindowManager(WindowManagerReply.Answers);
                        Assert.Throws<NativeWindowException>(() => window.WindowMode = WindowMode.ExclusiveFullscreen);
                    },
                })
                {
                    Leaves(held);
                    Minimized(id, true);
                    window.MoveTo(held.X, 10);
                    Minimized(id, false);
                    window.ServiceWindow();
                    request();
                    window.ServiceWindow();
                    AssertBounds(held, window);
                    Maximize(id);
                    window.ServiceWindow();
                    Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                    window.MoveTo(300, 200);
                    window.ServiceWindow();
                }
                break;
            case "bounds-restored-late":
                Maximize(id);
                window.ServiceWindow();
                Minimized(id, true);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                Minimized(id, false);
                Maximize(id);
                for (int turn = 0; turn < 2; turn++)
                {
                    window.ServiceWindow();
                    Assert.Equal((HostWindowState.Maximized, WindowBorderTarget.Resizable), window.HostState);
                    AssertReports(WindowMode.BorderlessFullscreen, placed, window);
                    // Asked once, SDL's restore does not take the focus on every turn.
                    Assert.Equal(turn == 0 ? 1 : 0, IsFocused(id));
                    Focus(0);
                }
                Minimized(id, true);
                window.ServiceWindow();
                Minimized(id, false);
                Maximize(id);
                window.ServiceWindow();
                Assert.Equal(1, IsFocused(id));
                AnswerRequests(id);
                window.ServiceWindow();
                AssertCovers(monitors[0], window);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(placed, window);
                break;
            case "bounds-wayland":
                var (originX, originY) = (window.WindowX, window.WindowY);
                foreach (var mode in new[] { WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen })
                {
                    Leaves((originX, originY, 500, 350));
                    window.WindowMode = mode;
                    var reported = window.CurrentDisplay;
                    Assert.Equal((mode, 500, 350), (reported.WindowMode, reported.Width, reported.Height));
                    Assert.Equal((window.WindowX, window.WindowY), (reported.X, reported.Y));
                    window.WindowMode = WindowMode.Windowed;
                    Assert.Equal((500, 350), (window.WindowWidth, window.WindowHeight));
                    window.ServiceWindow();
                    Leaves((originX, originY, 400, 300));
                }
                // Only the compositor moves the window, so a monitor is no reason to restore it.
                Minimized(id, true);
                window.MoveToMonitor(1);
                Minimized(id, false);
                Maximize(id);
                window.ServiceWindow();
                Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }

        // The player moves or resizes the window between two turns.
        void Leaves((int X, int Y, int Width, int Height) bounds)
        {
            if (bounds == (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight)) return;
            RestoreCompositorBounds(id, bounds.X, bounds.Y, bounds.Width, bounds.Height);
            window.ServiceWindow();
        }
    }

    // SDL places an X11 window by the frame it knows, and the window manager can take turns to give it back.
    static void ReplayFrameOnTheWayBack(string scenario)
    {
        using var window = CreateWindow("frame replay");
        uint id = Open(window, "frame replay", WindowManagerReply.Answers);
        window.MoveTo(90, 70);
        window.ServiceWindow();
        bool refused = scenario == "bounds-frame-size-refused";
        foreach (var (x, y) in new[] { (200, 150), (60, 40), (4, 30) })
        {
            RestoreCompositorBounds(id, x, y, 400, 300);
            window.ServiceWindow();
            for (int trip = 0; trip < 4; trip++)
            {
                AnswerInTurns();
                window.WindowMode = WindowMode.BorderlessFullscreen;
                AnswerRequests(id);
                window.ServiceWindow();
                AssertCovers(window.Monitors[0], window);

                AnswerInTurns(takesSize: !refused);
                window.WindowMode = WindowMode.Windowed;
                if (scenario == "bounds-frame-at-once") AnswerRequests(id);
                if (scenario == "bounds-frame-first")
                {
                    Assert.True(AnswerNext(id));
                    window.ServiceWindow();
                    AnswerRequests(id);
                }
                do window.ServiceWindow();
                while (AnswerNext(id));
                if (refused) break;
                AssertBounds((x, y, 400, 300), window);
                AssertReports(WindowMode.Windowed, (x, y, 400, 300), window);
            }
            if (!refused) continue;

            Assert.Equal((x, y), (window.WindowX, window.WindowY));
            RestoreCompositorBounds(id, x + 20, y + 10, window.WindowWidth, window.WindowHeight);
            window.ServiceWindow();
            Assert.False(AnswerNext(id));
            var dragged = window.CurrentDisplay;
            Assert.Equal((x + 20, y + 10), (dragged.X, dragged.Y));
            Assert.Equal((x + 20, y + 10), (window.WindowX, window.WindowY));
        }
    }

    // The window manager does not restore the window, and a plan waits for that until somebody asks for something else.
    static void ReplayHeldPlan(string scenario)
    {
        using var window = CreateWindow("held replay");
        uint id = Open(window, "held replay", WindowManagerReply.AnswersLate);
        var placed = (60, 40, 400, 300);
        RestoreCompositorBounds(id, 60, 40, 400, 300);
        window.ServiceWindow();
        switch (scenario)
        {
            case "bounds-held-mode":
                Hold(() => window.WindowMode = WindowMode.BorderlessFullscreen);
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                Assert.Equal(HostWindowState.Fullscreen, window.HostState.State);
                AssertReports(WindowMode.ExclusiveFullscreen, placed, window);
                break;
            case "bounds-held-repeated":
                // The window manager maximizes the window by itself after a return from borderless.
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.ServiceWindow();
                HoldMaximized(id);
                window.WindowMode = WindowMode.Windowed;
                window.ServiceWindow();
                AnswerRequests(id);
                for (int turn = 0; turn < 3; turn++) window.ServiceWindow();
                Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                Assert.Equal(HostWindowState.Fullscreen, window.HostState.State);
                AssertReports(WindowMode.ExclusiveFullscreen, placed, window);
                break;
            case "bounds-held-size":
                Hold(() => window.WindowMode = WindowMode.BorderlessFullscreen);
                window.Resize(500, 350);
                Assert.Equal(0, Bordered(id));
                AnswerRequests(id);
                // SDL places the window before it grows, so the panel holds it lower.
                Assert.Equal((window.Monitors[0].Width, window.Monitors[0].Height), (window.WindowWidth, window.WindowHeight));
                window.WindowMode = WindowMode.Windowed;
                AssertBounds((60, 40, 500, 350), window);
                break;
            case "bounds-held-place":
                Hold(() => window.Resize(500, 350));
                window.MoveTo(200, 150);
                AnswerRequests(id);
                AssertBounds((200, 150, 500, 350), window);
                break;
            case "bounds-held-monitor":
                Hold(() => window.MoveTo(200, 150));
                window.MoveToMonitor(1);
                AnswerRequests(id);
                var (x, y) = WindowPlacement.CenterOn(window.Monitors[1], 400, 300);
                AssertBounds((x, y, 400, 300), window);
                break;
            case "bounds-held-minimized":
                Hold(() => window.Resize(500, 350));
                Minimized(id, true);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.MoveTo(200, 150);
                Assert.Equal((HostWindowState.Minimized, 1), (window.HostState.State, Bordered(id)));
                Minimized(id, false);
                AssertReports(WindowMode.BorderlessFullscreen, (200, 150, 500, 350), window);
                window.ServiceWindow();
                AssertCovers(window.Monitors[0], window);
                break;
            case "bounds-held-again":
                // Restored and maximized again since the last turn, the window has to be restored once more.
                Hold(() => window.Resize(500, 350));
                AnswerRequests(id);
                Maximize(id);
                window.MoveTo(200, 150);
                AnswerRequests(id);
                AssertBounds((200, 150, 500, 350), window);
                break;
            case "bounds-held-refused":
                Hold(() => window.Resize(500, 350));
                RefuseRestores();
                Assert.Throws<NativeWindowException>(() => window.WindowMode = WindowMode.BorderlessFullscreen);
                Assert.Equal(WindowMode.Windowed, window.WindowMode);
                break;
            case "bounds-held-refused-earlier":
                // Whoever asked for the mode has gone on, and the size is nobody's reason to hear of it.
                Hold(() => window.WindowMode = WindowMode.BorderlessFullscreen);
                RefuseRestores();
                window.Resize(500, 350);
                Assert.Equal(WindowMode.Windowed, window.WindowMode);
                break;
            case "bounds-exclusive-unrestored":
                Hold(() => window.WindowMode = WindowMode.ExclusiveFullscreen, holds: false);
                Assert.Equal(HostWindowState.Fullscreen, window.HostState.State);
                AssertReports(WindowMode.ExclusiveFullscreen, placed, window);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }

        void Hold(Action plan, bool holds = true)
        {
            Maximize(id);
            window.ServiceWindow();
            Minimized(id, true);
            plan();
            Minimized(id, false);
            Maximize(id);
            for (int turn = 0; turn < 3; turn++) window.ServiceWindow();
            if (holds) Assert.Equal((HostWindowState.Maximized, WindowBorderTarget.Resizable), window.HostState);
        }
    }

    // The player undocks the machine while the game covers a display.
    static void ReplayGoneDisplay(string scenario)
    {
        using var window = CreateWindow("gone replay");
        uint id = Open(window, "gone replay", WindowManagerReply.Answers);
        bool bySystem = scenario.EndsWith("system", StringComparison.Ordinal);
        string entry = bySystem ? "bounds-system" : scenario == "bounds-gone-exclusive" ? "bounds-exclusive" : "bounds-borderless";
        if (entry != "bounds-borderless") ReportExitFirst();
        window.MoveTo(90, 70);

        // Twenty points of the window are on the display, and that is where the player left it.
        RestoreCompositorBounds(id, -380, 150, 400, 300);
        window.ServiceWindow();
        Enter(window, id, entry);
        Leave();
        AssertBounds((-380, 150, 400, 300), window);

        var left = (X: window.Monitors[1].X + 200, Y: 150, Width: 400, Height: 300);
        bool asked = scenario.StartsWith("bounds-gone-asked", StringComparison.Ordinal);
        if (!asked) RestoreCompositorBounds(id, left.X, left.Y, left.Width, left.Height);
        window.ServiceWindow();
        Enter(window, id, entry);
        if (asked) window.MoveTo(left.X, left.Y);
        if (scenario == "bounds-gone-minimized")
        {
            Minimized(id, true);
            window.WindowMode = WindowMode.Windowed;
        }
        if (scenario == "bounds-gone-repeated")
        {
            // The window manager has the window maximized, and says so once the display is gone.
            HoldMaximized(id);
            window.WindowMode = WindowMode.Windowed;
        }
        RemoveDisplay(1);
        window.ServiceWindow();
        // It can come back before the window does.
        AssertReports(window.WindowMode, left, window);
        if (scenario == "bounds-gone-minimized") Minimized(id, false);
        else if (scenario == "bounds-gone-repeated") AnswerRequests(id);
        else Leave();
        window.ServiceWindow();

        var (x, y) = WindowPlacement.ClampVisible(left.X, left.Y, left.Width, left.Height, window.Monitors);
        Assert.NotEqual(left.X, x);
        AssertBounds((x, y, left.Width, left.Height), window);
        AssertReports(WindowMode.Windowed, (x, y, left.Width, left.Height), window);

        void Leave()
        {
            if (bySystem) LeaveSystemFullscreen(id);
            else window.WindowMode = WindowMode.Windowed;
            window.ServiceWindow();
            AnswerRequests(id);
            window.ServiceWindow();
        }
    }

    // The system has the bounds of a window that was maximized before exclusive fullscreen, and gives them back.
    static void ReplayMaximizedOnAGoneDisplay(string scenario)
    {
        using var window = CreateWindow("gone maximized replay");
        uint id = Open(window, "gone maximized replay", WindowManagerReply.Answers);
        var gone = window.Monitors[1];
        bool asked = scenario.EndsWith("asked", StringComparison.Ordinal);
        RestoreCompositorBounds(id, asked ? 60 : gone.X + 200, 150, 400, 300);
        window.ServiceWindow();
        Maximize(id);
        window.ServiceWindow();
        bool bySystem = scenario.StartsWith("bounds-gone-maximized", StringComparison.Ordinal);
        if (bySystem)
        {
            Fullscreen(id, true);
            window.ServiceWindow();
        }
        else
        {
            ReportExitFirst();
            PutBackAtOnce();
            window.WindowMode = WindowMode.ExclusiveFullscreen;
        }
        if (asked) window.MoveTo(gone.X + 200, 150);
        RemoveDisplay(1);
        if (bySystem)
        {
            Fullscreen(id, false);
            window.ServiceWindow();
        }
        else window.WindowMode = WindowMode.Windowed;

        if (bySystem && !asked)
        {
            Assert.Equal(HostWindowState.Maximized, window.HostState.State);
            return;
        }
        var (x, y) = WindowPlacement.ClampVisible(gone.X + 200, 150, 400, 300, window.Monitors);
        AssertBounds((x, y, 400, 300), window);
    }

    // In windowed mode a game can put its window anywhere, and a refused fullscreen is no return.
    static void ReplayOffScreen()
    {
        using var window = CreateWindow("off-screen replay");
        EnableFullscreenControls();
        AddScaledDisplay(1);
        DeferFullscreenEntry(false);
        window.Show();
        uint id = Window("off-screen replay");
        window.Resize(400, 300);
        window.MoveTo(5000, 5000);
        AssertBounds((5000, 5000, 400, 300), window);
        Assert.Throws<NativeWindowException>(() => window.WindowMode = WindowMode.ExclusiveFullscreen);
        AssertBounds((5000, 5000, 400, 300), window);
        window.MoveTo(60, 40);
        Minimized(id, true);
        window.MoveTo(5000, 5000);
        Minimized(id, false);
        window.ServiceWindow();
        AssertBounds((5000, 5000, 400, 300), window);
    }

    // Windows rescales a window that moves to a display of another scale, but the size beside the place was asked for.
    static void ReplayBoundsOnAnotherScale()
    {
        using var window = CreateWindow("scale replay");
        EnableFullscreenControls();
        AddScaledDisplay(1.5f);
        window.Show();
        var monitors = window.Monitors;
        var placed = (monitors[1].X + 60, 40, 400, 300);
        window.ApplyDisplay(window.CurrentDisplay with { X = placed.Item1, Y = 40, Width = 400, Height = 300 });
        AssertBounds(placed, window);
        window.WindowMode = WindowMode.BorderlessFullscreen;
        window.MoveToMonitor(0);
        window.MoveTo(placed.Item1, 40);
        AssertCovers(monitors[0], window);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(placed, window);
    }

    // A game saves what CurrentDisplay gives at any time, and applies it at its next start.
    static void ReplaySavedBounds()
    {
        var placed = (X: 200, Y: 150, Width: 500, Height: 350);
        foreach (string entry in new[] { "bounds-borderless", "bounds-exclusive", "bounds-system" })
        {
            DisplaySettings saved;
            using (var closing = CreateWindow("closing replay"))
            {
                uint id = Open(closing, "closing replay", WindowManagerReply.Answers);
                closing.MoveTo(90, 70);
                RestoreCompositorBounds(id, placed.X, placed.Y, placed.Width, placed.Height);
                closing.ServiceWindow();
                Enter(closing, id, entry);
                saved = closing.CurrentDisplay;
            }

            using var window = CreateWindow("saved replay");
            Open(window, "saved replay", WindowManagerReply.Answers);
            window.ApplyDisplay(saved);
            window.EnsureVisible();
            AssertCovers(window.Monitors[0], window);
            Assert.Equal(saved, window.CurrentDisplay);
            window.WindowMode = WindowMode.Windowed;
            AssertBounds(placed, window);
        }
    }

    static uint Open(AppWindow window, string title, WindowManagerReply reply)
    {
        EnableFullscreenControls();
        AddScaledDisplay(1);
        FollowWindowManager(reply);
        window.Show();
        window.ServiceWindow();
        return Window(title);
    }

    static WindowMode Enter(AppWindow window, uint id, string entry)
    {
        if (entry == "bounds-system")
        {
            EnterSystemFullscreen(id);
            // A game can read the bounds before a turn has seen the change.
            var early = window.CurrentDisplay;
            Assert.NotEqual((window.WindowWidth, window.WindowHeight), (early.Width, early.Height));
            window.ServiceWindow();
        }
        else window.WindowMode = entry == "bounds-borderless" ? WindowMode.BorderlessFullscreen : WindowMode.ExclusiveFullscreen;
        return window.WindowMode;
    }
}
