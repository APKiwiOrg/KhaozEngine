using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowReplayTests
{
    [NativeTheory]
    [InlineData("state-outside-exit")]
    [InlineData("state-outside-exit-with-request")]
    [InlineData("state-refused-entry")]
    [InlineData("state-exit-first-resized")]
    [InlineData("state-exit-first-resized-maximized")]
    [InlineData("state-exit-first-unplaced")]
    [InlineData("state-exit-first-unplaced-maximized")]
    [InlineData("state-exit-first-display-sized")]
    [InlineData("state-exit-first-system")]
    [InlineData("state-exit-first-system-apply")]
    [InlineData("state-exit-first-system-borderless")]
    [InlineData("state-maximized-resize")]
    [InlineData("state-maximized-move")]
    [InlineData("state-maximized-apply")]
    [InlineData("state-maximized-apply-borderless")]
    [InlineData("state-maximized-apply-exclusive")]
    [InlineData("state-maximized-apply-minimized")]
    [InlineData("state-maximized-apply-changed")]
    [InlineData("state-maximized-wayland")]
    [InlineData("state-minimized-borderless")]
    [InlineData("state-minimized-from-maximized")]
    [InlineData("state-minimized-replaced")]
    [InlineData("state-minimized-exclusive")]
    [InlineData("state-minimized-refused")]
    [InlineData("state-minimized-leaves-fullscreen")]
    [InlineData("state-minimized-edge")]
    [InlineData("state-minimized-edge-with-request")]
    [InlineData("state-minimized-exit-timeout")]
    [InlineData("state-minimized-move-refused")]
    [InlineData("state-minimized-restore-refused")]
    [InlineData("state-minimized-snapshot")]
    [InlineData("state-minimized-monitor")]
    [InlineData("state-minimized-monitor-then-move")]
    [InlineData("state-minimized-monitor-gone")]
    [InlineData("state-minimized-bounds")]
    [InlineData("state-minimized-apply")]
    public Task Native_requests_on_a_maximized_or_minimized_window_take_effect(string scenario) => Run(scenario);
}

public sealed partial class AppWindowDisposalTests
{
    internal static void ReplayStateRequest(string scenario)
    {
        var calls = new List<string>();
        using var window = CreateWindow("state replay",
            new HostResumeDevice(() => calls.Add("resume"))
            {
                OnResizeSwapchain = (width, height) => calls.Add($"resize {width}x{height}"),
            },
            kind: scenario == "state-maximized-wayland" ? GpuWindowKind.Wayland
                : scenario.StartsWith("state-exit-first", StringComparison.Ordinal) ? GpuWindowKind.X11 : default);
        EnableFullscreenControls();
        AddScaledDisplay(1);
        if (scenario is "state-refused-entry" or "state-minimized-refused") DeferFullscreenEntry(false);
        // The minimized rows keep the first fixture, which drops what SDL drops for a minimized Win32 window.
        if (!scenario.StartsWith("state-minimized", StringComparison.Ordinal) || scenario == "state-minimized-apply")
            FollowWindowManager(WindowManagerReply.Answers);
        window.Show();
        uint id = Window("state replay");
        var monitors = window.Monitors;
        var windowed = (X: 60, Y: 40, Width: 400, Height: 300);
        window.Resize(windowed.Width, windowed.Height);
        if (!scenario.StartsWith("state-exit-first-unplaced", StringComparison.Ordinal)) window.MoveTo(windowed.X, windowed.Y);
        if (scenario.StartsWith("state-exit-first", StringComparison.Ordinal)) ReportExitFirst();
        Settle(window);

        switch (scenario)
        {
            case "state-outside-exit":
                Maximize(id);
                var maximized = window.CurrentDisplay;
                Fullscreen(id, true);
                window.ServiceWindow();
                Assert.Equal(WindowMode.ExclusiveFullscreen, window.WindowMode);
                Fullscreen(id, false);
                window.ServiceWindow();
                Assert.Equal(maximized, window.CurrentDisplay);
                ReturnsThroughBorderless(window, windowed);
                break;
            case "state-outside-exit-with-request":
                Maximize(id);
                Fullscreen(id, true);
                window.ServiceWindow();
                window.Resize(500, 350);
                window.MoveTo(200, 150);
                Fullscreen(id, false);
                window.ServiceWindow();
                AssertBounds((200, 150, 500, 350), window);
                break;
            case "state-refused-entry":
                Maximize(id);
                var untouched = window.CurrentDisplay;
                Assert.Throws<NativeWindowException>(() => window.WindowMode = WindowMode.ExclusiveFullscreen);
                Assert.Equal(untouched, window.CurrentDisplay);
                ReturnsThroughBorderless(window, windowed);
                // A snapshot takes it to the other display before the entry, and the refusal brings it back.
                Assert.Throws<NativeWindowException>(() => window.ApplyDisplay(new DisplaySettings(PresentMode.Immediate, 0,
                    WindowMode.ExclusiveFullscreen, monitors[1].Width, monitors[1].Height, monitors[1].X, monitors[1].Y)));
                Settle(window);
                AssertBounds(windowed, window);
                // A request for the bounds it has changes nothing about that.
                Maximize(id);
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30 });
                Assert.Throws<NativeWindowException>(() => window.WindowMode = WindowMode.ExclusiveFullscreen);
                Assert.Equal(WindowMode.Windowed, window.WindowMode);
                Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                // Nor does a snapshot of its own display, which has nowhere to take it.
                Assert.Throws<NativeWindowException>(() => window.ApplyDisplay(new DisplaySettings(PresentMode.Immediate, 0,
                    WindowMode.ExclusiveFullscreen, monitors[0].Width, monitors[0].Height, monitors[0].X, monitors[0].Y)));
                Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                break;
            case "state-exit-first-resized":
            case "state-exit-first-resized-maximized":
            case "state-exit-first-unplaced":
            case "state-exit-first-unplaced-maximized":
                RestoreCompositorBounds(id, 70, 50, 320, 240);
                if (scenario.EndsWith("maximized", StringComparison.Ordinal)) Maximize(id);
                bool resized = scenario.StartsWith("state-exit-first-resized", StringComparison.Ordinal);
                if (resized) window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30 });
                else window.EnsureVisible();
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                AssertCovers(monitors[0], window);
                window.WindowMode = WindowMode.Windowed;
                AnswerRequests(id);
                if (scenario.EndsWith("maximized", StringComparison.Ordinal))
                {
                    // The window manager maximizes the window again, a turn after the end of fullscreen.
                    Assert.Equal(HostWindowState.Maximized, window.HostState.State);
                    window.ServiceWindow();
                }
                AssertBounds((70, 50, 320, 240), window);
                Settle(window);
                AssertBounds((70, 50, 320, 240), window);
                break;
            case "state-exit-first-display-sized":
                window.Resize(monitors[0].Width, monitors[0].Height);
                window.MoveTo(10, 40);
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                window.WindowMode = WindowMode.Windowed;
                AnswerRequests(id);
                AssertBounds((10, 40, monitors[0].Width, monitors[0].Height), window);
                // Dragged by the player, it keeps the size of the display it left.
                Settle(window);
                RestoreCompositorBounds(id, 110, 90, monitors[0].Width, monitors[0].Height);
                window.ApplyDisplay(window.CurrentDisplay with { WindowMode = WindowMode.BorderlessFullscreen });
                window.WindowMode = WindowMode.Windowed;
                AssertBounds((110, 90, monitors[0].Width, monitors[0].Height), window);
                break;
            case "state-exit-first-system":
            case "state-exit-first-system-apply":
            case "state-exit-first-system-borderless":
                RestoreCompositorBounds(id, 70, 50, 320, 240);
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30 });
                EnterSystemFullscreen(id);
                window.ServiceWindow();
                Assert.Equal(WindowMode.ExclusiveFullscreen, window.WindowMode);
                if (scenario == "state-exit-first-system") window.WindowMode = WindowMode.Windowed;
                else
                {
                    LeaveSystemFullscreen(id);
                    window.ServiceWindow();
                }
                Assert.Equal(WindowMode.Windowed, window.WindowMode);
                if (scenario == "state-exit-first-system-apply")
                    window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 60 });
                if (scenario == "state-exit-first-system-borderless")
                {
                    window.WindowMode = WindowMode.BorderlessFullscreen;
                    AnswerRequests(id);
                    AssertCovers(monitors[0], window);
                    window.WindowMode = WindowMode.Windowed;
                    // The window never showed its own bounds after the exit, but the host knows them from before.
                    AssertBounds((70, 50, 320, 240), window);
                    break;
                }
                AnswerRequests(id);
                AssertBounds((70, 50, 320, 240), window);
                window.ServiceWindow();
                ReturnsThroughBorderless(window, (70, 50, 320, 240));
                // Once it is back, a window can be as large as its display.
                Settle(window);
                RestoreCompositorBounds(id, 10, 40, monitors[0].Width, monitors[0].Height);
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 90 });
                ReturnsThroughBorderless(window, (10, 40, monitors[0].Width, monitors[0].Height));
                break;
            case "state-maximized-resize":
                Maximize(id);
                window.Resize(500, 350);
                AssertBounds((windowed.X, windowed.Y, 500, 350), window);
                break;
            case "state-maximized-move":
                Maximize(id);
                window.MoveTo(200, 150);
                AssertBounds((200, 150, windowed.Width, windowed.Height), window);
                break;
            case "state-maximized-apply":
                Maximize(id);
                Focus(0);
                var shown = window.CurrentDisplay;
                window.ApplyDisplay(shown);
                window.EnsureVisible();
                window.Resize(shown.Width, shown.Height);
                window.MoveTo(shown.X, shown.Y);
                Assert.Equal(shown, window.CurrentDisplay);
                Assert.Equal(0, IsFocused(id));
                break;
            case "state-maximized-apply-borderless":
            case "state-maximized-apply-exclusive":
            case "state-maximized-apply-minimized":
                Maximize(id);
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30 });
                if (scenario == "state-maximized-apply-minimized") Minimized(id, true);
                window.WindowMode = scenario == "state-maximized-apply-exclusive"
                    ? WindowMode.ExclusiveFullscreen : WindowMode.BorderlessFullscreen;
                if (scenario == "state-maximized-apply-minimized")
                {
                    Minimized(id, false);
                    Maximize(id);
                    window.ServiceWindow();
                }
                AssertCovers(monitors[0], window);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(windowed, window);
                Maximize(id);
                window.ApplyDisplay(window.CurrentDisplay with { WindowMode = WindowMode.BorderlessFullscreen });
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(windowed, window);
                // The player's own bounds of a normal window are remembered by the same request.
                RestoreCompositorBounds(id, 70, 50, 320, 240);
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 60 });
                ReturnsThroughBorderless(window, (70, 50, 320, 240));
                break;
            case "state-maximized-apply-changed":
                // One changed value makes the whole snapshot a request, as the Silk host takes it.
                Maximize(id);
                var snapshot = window.CurrentDisplay;
                window.ApplyDisplay(snapshot with { Width = 500, Height = 350 });
                AssertBounds((snapshot.X, snapshot.Y, 500, 350), window);
                Maximize(id);
                window.ApplyDisplay(snapshot with { X = 90, Y = 70 });
                AssertBounds((90, 70, snapshot.Width, snapshot.Height), window);
                break;
            case "state-maximized-wayland":
                Maximize(id);
                var unplaced = window.CurrentDisplay;
                window.MoveTo(200, 150);
                Assert.Equal(unplaced, window.CurrentDisplay);
                window.Resize(500, 350);
                Assert.Equal((500, 350), (window.WindowWidth, window.WindowHeight));
                Minimized(id, true);
                window.MoveTo(10, 20);
                window.MoveToMonitor(1);
                ReturnsTo((window.WindowX, window.WindowY, 500, 350), window, id);
                Minimized(id, true);
                window.ApplyDisplay(window.CurrentDisplay with { Width = 520, Height = 360, X = 10, Y = 20 });
                ReturnsTo((window.WindowX, window.WindowY, 520, 360), window, id);
                Minimized(id, true);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                ReturnsTo((window.WindowX, window.WindowY, monitors[0].Width, monitors[0].Height), window, id);
                // SDL gives every Wayland window its display's origin, so a place cannot tell a window of the display's size.
                window.WindowMode = WindowMode.Windowed;
                Settle(window);
                RestoreCompositorBounds(id, monitors[0].X, monitors[0].Y, monitors[0].Width, monitors[0].Height);
                Fullscreen(id, true);
                window.ServiceWindow();
                Fullscreen(id, false);
                Settle(window);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.WindowMode = WindowMode.Windowed;
                Assert.Equal((monitors[0].Width, monitors[0].Height), (window.WindowWidth, window.WindowHeight));
                break;
            case "state-minimized-borderless":
                Minimized(id, true);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                Assert.Equal(WindowMode.BorderlessFullscreen, window.WindowMode);
                Assert.Equal(HostWindowState.Minimized, window.HostState.State);
                ReturnsTo(Covering(monitors[0]), window, id);
                // Applied once, so a later turn leaves what the player did since.
                RestoreCompositorBounds(id, 10, 20, 300, 200);
                window.ServiceWindow();
                AssertBounds((10, 20, 300, 200), window);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(windowed, window);
                break;
            case "state-minimized-from-maximized":
                Maximize(id);
                Minimized(id, true);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.MoveToMonitor(1);
                ReturnsTo(Covering(monitors[1]), window, id, maximized: true);
                break;
            case "state-minimized-replaced":
                Minimized(id, true);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.MoveToMonitor(1);
                window.WindowMode = WindowMode.Windowed;
                window.Resize(500, 350);
                window.MoveTo(200, 150);
                Assert.Equal(WindowMode.Windowed, window.WindowMode);
                ReturnsTo((200, 150, 500, 350), window, id);
                // The window is back, but no turn has seen it yet.
                Minimized(id, true);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.MoveToMonitor(1);
                Minimized(id, false);
                window.WindowMode = WindowMode.Windowed;
                window.MoveTo(90, 70);
                window.ServiceWindow();
                Assert.Equal(WindowMode.Windowed, window.WindowMode);
                AssertBounds((90, 70, 500, 350), window);
                break;
            case "state-minimized-exclusive":
                Minimized(id, true);
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                Assert.Equal(WindowMode.ExclusiveFullscreen, window.WindowMode);
                window.MoveToMonitor(1);
                window.MoveTo(200, 150);
                window.Resize(500, 350);
                AssertBounds(windowed, window);
                window.ServiceWindow();
                calls.Clear();
                var fullscreen = window.CurrentDisplay;
                Minimized(id, false);
                bool returned = false;
                window.Run(frame =>
                {
                    if (returned)
                    {
                        AssertBounds((200, 150, 500, 350), window);
                        window.Close();
                        return;
                    }
                    returned = true;
                    Assert.Equal(HostWindowState.Fullscreen, window.HostState.State);
                    AssertCovers(monitors[1], window);
                    Assert.Equal((monitors[1].Width, monitors[1].Height), (frame.Width, frame.Height));
                    Assert.Equal([$"resize {monitors[1].Width}x{monitors[1].Height}", "resume"], calls);
                    Assert.Equal(fullscreen, window.CurrentDisplay);
                    Fullscreen(id, false);
                });
                Assert.True(returned);
                break;
            case "state-minimized-refused":
                Minimized(id, true);
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                Minimized(id, false);
                window.ServiceWindow();
                Assert.Equal(WindowMode.Windowed, window.WindowMode);
                AssertBounds(windowed, window);
                break;
            case "state-minimized-leaves-fullscreen":
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                Minimized(id, true);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.WindowMode = WindowMode.Windowed;
                Assert.Equal(HostWindowState.Minimized, window.HostState.State);
                Assert.True(StaysFullscreen(window));
                ReturnsTo(windowed, window, id);
                Assert.Equal(HostWindowState.Normal, window.HostState.State);
                // A place the return has given the window is not given again at the system's next exit.
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                window.MoveTo(200, 150);
                Minimized(id, true);
                window.WindowMode = WindowMode.Windowed;
                ReturnsTo((200, 150, windowed.Width, windowed.Height), window, id);
                Fullscreen(id, true);
                window.ServiceWindow();
                Fullscreen(id, false);
                RestoreCompositorBounds(id, 57, 73, 117, 83);
                window.ServiceWindow();
                AssertBounds((57, 73, 117, 83), window);
                break;
            case "state-minimized-edge":
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                Minimized(id, true);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                Fullscreen(id, false);
                RestoreCompositorBounds(id, windowed.X, windowed.Y, windowed.Width, windowed.Height);
                ReturnsTo(Covering(monitors[0]), window, id);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(windowed, window);
                break;
            case "state-minimized-edge-with-request":
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                window.Resize(500, 350);
                Minimized(id, true);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                Fullscreen(id, false);
                RestoreCompositorBounds(id, windowed.X, windowed.Y, windowed.Width, windowed.Height);
                ReturnsTo(Covering(monitors[0]), window, id);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds((windowed.X, windowed.Y, 500, 350), window);
                break;
            case "state-minimized-exit-timeout":
                ReturnsWithTheExitOpen(() => { });
                LandsCovering(monitors[0]);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds(windowed, window);
                // The monitor asked for with the mode holds, also after a later position.
                ReturnsWithTheExitOpen(() =>
                {
                    window.MoveToMonitor(1);
                    window.MoveTo(200, 150);
                });
                LandsCovering(monitors[1]);
                window.WindowMode = WindowMode.Windowed;
                AssertBounds((200, 150, windowed.Width, windowed.Height), window);
                // A later monitor replaces it, and borderless asked again keeps that one.
                window.MoveTo(windowed.X, windowed.Y);
                ReturnsWithTheExitOpen(() => window.MoveToMonitor(0));
                window.MoveToMonitor(1);
                DeferFullscreenEntry(true);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                AssertCovers(monitors[1], window);
                window.WindowMode = WindowMode.Windowed;
                var centred = WindowPlacement.CenterOn(monitors[1], windowed.Width, windowed.Height);
                AssertBounds((centred.X, centred.Y, windowed.Width, windowed.Height), window);
                // Another mode drops it, though the exit never landed and the cancellation is not confirmed.
                window.MoveTo(windowed.X, windowed.Y);
                ReturnsWithTheExitOpen(() => window.MoveToMonitor(1), FullscreenReply.StallExit);
                DeferFullscreenEntry(true);
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                window.ServiceWindow();
                window.WindowMode = WindowMode.BorderlessFullscreen;
                AssertCovers(monitors[0], window);
                break;
            case "state-minimized-move-refused":
                Minimized(id, true);
                window.MoveTo(200, 150);
                window.MoveToMonitor(1);
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                RefuseMoves();
                Minimized(id, false);
                window.ServiceWindow();
                Assert.Equal(WindowMode.ExclusiveFullscreen, window.WindowMode);
                AssertCovers(monitors[0], window);
                Minimized(id, true);
                window.WindowMode = WindowMode.Windowed;
                window.MoveToMonitor(1);
                Minimized(id, false);
                window.ServiceWindow();
                Assert.Equal(WindowMode.Windowed, window.WindowMode);
                Assert.Equal(HostWindowState.Normal, window.HostState.State);
                Assert.Equal((windowed.Width, windowed.Height), (window.WindowWidth, window.WindowHeight));
                break;
            case "state-minimized-restore-refused":
                Maximize(id);
                var unrestored = window.CurrentDisplay;
                Minimized(id, true);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                RefuseRestores();
                Minimized(id, false);
                Maximize(id);
                window.ServiceWindow();
                Assert.Equal(1, Bordered(id));
                Assert.Equal(unrestored, window.CurrentDisplay);
                // A refused snapshot leaves no display behind for the next borderless.
                Assert.Throws<NativeWindowException>(() => window.ApplyDisplay(new DisplaySettings(PresentMode.Immediate, 0,
                    WindowMode.BorderlessFullscreen, windowed.Width, windowed.Height, monitors[1].X + 60, 40)));
                Assert.Equal(WindowMode.Windowed, window.WindowMode);
                Minimized(id, false);
                window.ServiceWindow();
                window.WindowMode = WindowMode.BorderlessFullscreen;
                AssertCovers(monitors[0], window);
                break;
            case "state-minimized-snapshot":
                window.WindowMode = WindowMode.BorderlessFullscreen;
                Minimized(id, true);
                window.WindowMode = WindowMode.Windowed;
                AssertReports(WindowMode.Windowed, windowed, window);
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30 });
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 60 });
                window.EnsureVisible();
                AssertReports(WindowMode.BorderlessFullscreen, windowed, window);
                window.ApplyDisplay(window.CurrentDisplay with { WindowMode = WindowMode.Windowed });
                ReturnsTo(windowed, window, id);
                // The compositor chose these bounds, so the engine learns them from the window.
                Fullscreen(id, true);
                window.ServiceWindow();
                Fullscreen(id, false);
                RestoreCompositorBounds(id, 70, 50, 320, 240);
                window.ServiceWindow();
                Minimized(id, true);
                window.WindowMode = WindowMode.Windowed;
                ReturnsTo((70, 50, 320, 240), window, id);
                // The player's own size is known before the engine enters fullscreen, and before the return in the system's.
                RestoreCompositorBounds(id, 80, 60, 700, 500);
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30 });
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                Minimized(id, true);
                window.WindowMode = WindowMode.Windowed;
                ReturnsTo((80, 60, 700, 500), window, id);
                RestoreCompositorBounds(id, 90, 70, 640, 400);
                window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 60 });
                Fullscreen(id, true);
                window.ServiceWindow();
                Minimized(id, true);
                window.WindowMode = WindowMode.Windowed;
                AssertReports(WindowMode.Windowed, (90, 70, 640, 400), window);
                ReturnsTo((90, 70, 640, 400), window, id);
                break;
            case "state-minimized-monitor":
                Minimized(id, true);
                window.MoveToMonitor(1);
                var (x, y) = WindowPlacement.CenterOn(monitors[1], windowed.Width, windowed.Height);
                ReturnsTo((x, y, windowed.Width, windowed.Height), window, id);
                // Exclusive fullscreen stays on its display.
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                Minimized(id, true);
                window.MoveToMonitor(0);
                ReturnsTo(Covering(monitors[1]), window, id);
                // A snapshot that names the display already waited for keeps the centre that waits with it.
                window.WindowMode = WindowMode.Windowed;
                foreach (var changed in new Func<DisplaySettings, DisplaySettings>[]
                {
                    saved => saved with { FrameCapHz = 60 },
                    saved => saved with { WindowMode = WindowMode.ExclusiveFullscreen },
                    // One saved before 25.0.0 has the bounds of the display instead of a windowed place.
                    saved => saved with { X = monitors[1].X, Y = monitors[1].Y, Width = monitors[1].Width, Height = monitors[1].Height },
                })
                {
                    window.MoveTo(windowed.X, windowed.Y);
                    Minimized(id, true);
                    window.WindowMode = WindowMode.BorderlessFullscreen;
                    window.MoveToMonitor(1);
                    window.ApplyDisplay(changed(window.CurrentDisplay));
                    ReturnsTo(Covering(monitors[1]), window, id);
                    window.WindowMode = WindowMode.Windowed;
                    AssertBounds((x, y, windowed.Width, windowed.Height), window);
                }
                window.MoveTo(windowed.X, windowed.Y);
                // One that names the other display goes there, with a windowed place or with that display's bounds.
                foreach (var place in new[] { windowed, Covering(monitors[0]) })
                {
                    Minimized(id, true);
                    window.WindowMode = WindowMode.BorderlessFullscreen;
                    window.MoveToMonitor(1);
                    window.ApplyDisplay(window.CurrentDisplay with { X = place.X, Y = place.Y, Width = place.Width, Height = place.Height });
                    ReturnsTo(Covering(monitors[0]), window, id);
                    window.WindowMode = WindowMode.Windowed;
                    AssertBounds(windowed, window);
                }
                // A snapshot of the window's own display wins over an older position that waits for the other one.
                foreach (var mode in new[] { WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen })
                {
                    Minimized(id, true);
                    window.MoveTo(monitors[1].X + 60, 40);
                    window.ApplyDisplay(window.CurrentDisplay with { WindowMode = mode, X = windowed.X, Y = windowed.Y });
                    ReturnsTo(Covering(monitors[0]), window, id);
                    window.WindowMode = WindowMode.Windowed;
                    AssertBounds(windowed, window);
                }
                break;
            case "state-minimized-monitor-then-move":
                foreach (bool applies in new[] { false, true })
                {
                    Minimized(id, true);
                    window.WindowMode = WindowMode.BorderlessFullscreen;
                    window.MoveToMonitor(1);
                    window.MoveTo(200, 150);
                    // A snapshot that gives the place back as it was read asks for no other display.
                    if (applies) window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 60 });
                    ReturnsTo(Covering(monitors[1]), window, id);
                    window.WindowMode = WindowMode.Windowed;
                    AssertBounds((200, 150, windowed.Width, windowed.Height), window);
                }
                // The place kept for the exit is the one the window has now, but it leaves it for the monitor first.
                Minimized(id, true);
                window.WindowMode = WindowMode.ExclusiveFullscreen;
                window.MoveToMonitor(1);
                window.MoveTo(200, 150);
                ReturnsTo(Covering(monitors[1]), window, id);
                Fullscreen(id, false);
                RestoreCompositorBounds(id, monitors[1].X + 60, 40, windowed.Width, windowed.Height);
                window.ServiceWindow();
                AssertBounds((200, 150, windowed.Width, windowed.Height), window);
                // A launch monitor that the loop has not applied yet outranks the monitor that waits.
                window.InitialMonitor = InitialMonitor.Primary;
                Minimized(id, true);
                window.MoveToMonitor(1);
                window.ApplyDisplay(window.CurrentDisplay with { WindowMode = WindowMode.ExclusiveFullscreen });
                ReturnsTo(Covering(monitors[0]), window, id);
                break;
            case "state-minimized-monitor-gone":
                Minimized(id, true);
                window.MoveTo(200, 150);
                window.MoveToMonitor(1);
                window.Resize(500, 350);
                RemoveDisplay(1);
                ReturnsTo((200, 150, 500, 350), window, id);
                break;
            case "state-minimized-bounds":
                Minimized(id, true);
                window.Resize(500, 350);
                ReturnsTo((windowed.X, windowed.Y, 500, 350), window, id);
                Minimized(id, true);
                window.MoveTo(200, 150);
                window.EnsureVisible();
                ReturnsTo((200, 150, 500, 350), window, id);
                Minimized(id, true);
                window.MoveTo(5000, 5000);
                window.EnsureVisible();
                var (seenX, seenY) = WindowPlacement.ClampVisible(5000, 5000, 500, 350, monitors);
                ReturnsTo((seenX, seenY, 500, 350), window, id);
                Minimized(id, true);
                window.Resize(windowed.Width, windowed.Height);
                window.MoveTo(windowed.X, windowed.Y);
                ReturnsTo(windowed, window, id);
                Minimized(id, true);
                window.MoveToMonitor(0);
                window.MoveTo(monitors[1].X + 60, 40);
                window.WindowMode = WindowMode.BorderlessFullscreen;
                ReturnsTo(Covering(monitors[1]), window, id);
                break;
            case "state-minimized-apply":
                Maximize(id);
                var saved = window.CurrentDisplay;
                Minimized(id, true);
                Focus(0);
                window.ApplyDisplay(saved);
                Minimized(id, false);
                Maximize(id);
                window.ServiceWindow();
                Assert.Equal(saved, window.CurrentDisplay);
                Assert.Equal(0, IsFocused(id));
                ReturnsThroughBorderless(window, windowed);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }

        // Minimized in exclusive fullscreen, the window returns for borderless and SDL's wait for the exit times out.
        void ReturnsWithTheExitOpen(Action asked, FullscreenReply reply = FullscreenReply.TimeoutExit)
        {
            DeferFullscreenEntry(true);
            window.WindowMode = WindowMode.ExclusiveFullscreen;
            Assert.Equal(1, SetDeferredFullscreenEntry(reply));
            Minimized(id, true);
            window.WindowMode = WindowMode.BorderlessFullscreen;
            asked();
            Minimized(id, false);
            window.ServiceWindow();
            Assert.Equal(WindowMode.ExclusiveFullscreen, window.WindowMode);
            Assert.Equal(HostWindowState.Fullscreen, window.HostState.State);
        }

        void LandsCovering(MonitorInfo monitor)
        {
            Fullscreen(id, false);
            window.ServiceWindow();
            Assert.Equal(WindowMode.BorderlessFullscreen, window.WindowMode);
            AssertCovers(monitor, window);
        }
    }

    static void ReturnsThroughBorderless(AppWindow window, (int X, int Y, int Width, int Height) windowed)
    {
        window.WindowMode = WindowMode.BorderlessFullscreen;
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(windowed, window);
    }

    // CurrentDisplay names the bounds before the window has them, because a game can save it at any time.
    static void ReturnsTo((int X, int Y, int Width, int Height) expected, AppWindow window, uint id, bool maximized = false)
    {
        var reported = window.CurrentDisplay;
        Minimized(id, false);
        if (maximized) Maximize(id);
        window.ServiceWindow();
        AssertBounds(expected, window);
        Assert.Equal(reported, window.CurrentDisplay);
    }

    static void AssertReports(WindowMode mode, (int X, int Y, int Width, int Height) bounds, AppWindow window)
    {
        var reported = window.CurrentDisplay;
        Assert.Equal((mode, bounds), (reported.WindowMode, (reported.X, reported.Y, reported.Width, reported.Height)));
    }

    static unsafe bool StaysFullscreen(AppWindow window)
    {
        khaoz_platform_metrics metrics;
        khaoz_platform_result result;
        Assert.Equal(0, KhaozNative.khaoz_platform_window_metrics(
            (khaoz_platform_window*)window.NativeWindowForTests, &metrics, &result));
        return (metrics.flags & (uint)khaoz_platform_window_flag.KHAOZ_PLATFORM_WINDOW_FULLSCREEN) != 0;
    }

    static (int X, int Y, int Width, int Height) Covering(MonitorInfo monitor) =>
        (monitor.X, monitor.Y, monitor.Width, monitor.Height);

    static void AssertBounds((int X, int Y, int Width, int Height) expected, AppWindow window) =>
        Assert.Equal(expected, (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight));
}
