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
    [InlineData("bounds-maximized-after-the-time")]
    [InlineData("bounds-maximized-wayland")]
    [InlineData("bounds-maximized-in-place")]
    [InlineData("bounds-restored-late")]
    [InlineData("bounds-wayland")]
    [InlineData("bounds-asked-every-turn")]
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
}

public sealed partial class AppWindowDisposalTests
{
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

        using var window = CreateWindow("bounds replay", kind: scenario switch
        {
            "bounds-wayland" or "bounds-maximized-wayland" => GpuWindowKind.Wayland,
            "bounds-maximized-elsewhere" => GpuWindowKind.Win32,
            _ => GpuWindowKind.X11,
        });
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
                // Maximized before it has answered, the window owes no answer any more.
                window.MoveTo(90, 70);
                window.MoveTo(placed.X, placed.Y);
                Maximize(id);
                window.ServiceWindow();
                var maximized = (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight);
                AssertReports(WindowMode.Windowed, maximized, window);
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30 });
                window.Resize(window.WindowWidth, window.WindowHeight);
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
                Settle(window);
                AssertReports(WindowMode.Windowed, (200, 32, placed.Width, placed.Height), window);
                ReturnsThroughBorderless(window, (200, 32, placed.Width, placed.Height));
                Settle(window);
                // So does the system at the end of its fullscreen, even when the game reads the bounds before a turn has seen it.
                Fullscreen(id, true);
                window.ServiceWindow();
                Fullscreen(id, false);
                RestoreCompositorBounds(id, 57, 73, 417, 283);
                _ = window.CurrentDisplay;
                Settle(window);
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
                    Turns(window, 1, milliseconds: 1000);
                    Assert.Equal(mode, window.WindowMode);
                    if (mode == WindowMode.BorderlessFullscreen) AssertCovers(monitors[0], window);
                    window.WindowMode = WindowMode.Windowed;
                    AssertBounds((200, 150, 500, 350), window);

                    // Maximized by the player, the window stays so.
                    Settle(window);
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
            case "bounds-maximized-after-the-time":
                // The window touches the panel, so nothing moves it, and nothing ever answers the plan or its second request.
                Leaves((60, 32, 400, 300));
                Minimized(id, true);
                window.MoveTo(60, 10);
                Minimized(id, false);
                Settle(window);
                Maximize(id);
                window.ServiceWindow();
                Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                break;
            case "bounds-maximized-in-place":
                // The window looks as windowed mode wants it, until the window manager reports it as maximized.
                Minimized(id, true);
                window.ServiceWindow();
                window.WindowMode = WindowMode.Windowed;
                HoldMaximized(id);
                Minimized(id, false);
                window.ServiceWindow();
                AnswerRequests(id);
                Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                window.ServiceWindow();
                Assert.Equal(HostWindowState.Normal, window.HostState.State);
                AssertBounds(placed, window);
                break;
            case "bounds-maximized-wayland":
                // A compositor reports the state together with the size, so this one is the player's.
                Minimized(id, true);
                window.Resize(500, 350);
                HoldBounds(id);
                Minimized(id, false);
                window.ServiceWindow();
                Maximize(id);
                window.ServiceWindow();
                Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                break;
            case "bounds-asked-every-turn":
                for (int turn = 0; turn < 30; turn++)
                {
                    window.WindowMode = WindowMode.Windowed;
                    window.Resize(500, 350);
                    Turns(window, 1);
                }
                RestoreCompositorBounds(id, 200, 150, 500, 350);
                window.ServiceWindow();
                AssertReports(WindowMode.Windowed, (200, 150, 500, 350), window);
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
                // A fullscreen of the system leaves the size as it was until the compositor has had its time.
                Fullscreen(id, true);
                window.ServiceWindow();
                Fullscreen(id, false);
                RestoreCompositorBounds(id, originX, originY, 480, 330);
                window.ServiceWindow();
                Assert.Equal((400, 300), Sizes());
                Settle(window);
                Assert.Equal((480, 330), Sizes());

                // Back on another display, the window has another origin, but nobody asked for one.
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.WindowMode = WindowMode.Windowed;
                RestoreCompositorBounds(id, monitors[1].X, monitors[1].Y, 480, 330);
                Turns(window, 10);
                RestoreCompositorBounds(id, monitors[1].X, monitors[1].Y, 520, 360);
                window.ServiceWindow();
                Assert.Equal((520, 360), Sizes());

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

        (int Width, int Height) Sizes() => (window.CurrentDisplay.Width, window.CurrentDisplay.Height);

        // The player moves or resizes the window between two turns.
        void Leaves((int X, int Y, int Width, int Height) bounds)
        {
            if (bounds != (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight)) Drag(window, id, bounds);
        }
    }

    // The player has the window once the window system has had its time to answer.
    static void Drag(AppWindow window, uint id, (int X, int Y, int Width, int Height) bounds)
    {
        Settle(window);
        RestoreCompositorBounds(id, bounds.X, bounds.Y, bounds.Width, bounds.Height);
        window.ServiceWindow();
    }

    // The window manager does not restore the window, and a plan waits for that until somebody asks for something else.
    static void ReplayHeldPlan(string scenario)
    {
        using var window = CreateWindow("held replay", kind: GpuWindowKind.X11);
        uint id = Open(window, "held replay", WindowManagerReply.AnswersLate);
        var placed = (60, 40, 400, 300);
        Drag(window, id, placed);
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
