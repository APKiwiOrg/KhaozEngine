using System;
using KhaozEngine.Gpu;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowDisposalTests
{
    // The player undocks the machine while the game covers a display.
    static void ReplayGoneDisplay(string scenario)
    {
        using var window = CreateWindow("gone replay", kind: GpuWindowKind.X11);
        uint id = Open(window, "gone replay", WindowManagerReply.Answers);
        bool bySystem = scenario.EndsWith("system", StringComparison.Ordinal);
        string entry = bySystem ? "bounds-system" : scenario == "bounds-gone-exclusive" ? "bounds-exclusive" : "bounds-borderless";
        if (entry != "bounds-borderless") ReportExitFirst();
        window.MoveTo(90, 70);

        // Twenty points of the window are on the display, and that is where the player left it.
        Drag(window, id, (-380, 150, 400, 300));
        Enter(window, id, entry);
        Leave();
        AssertBounds((-380, 150, 400, 300), window);

        var left = (X: window.Monitors[1].X + 200, Y: 150, Width: 400, Height: 300);
        bool asked = scenario.StartsWith("bounds-gone-asked", StringComparison.Ordinal);
        if (asked) window.ServiceWindow();
        else Drag(window, id, left);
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

        // Asked for after the return, the place is not the one the window returns to.
        using var late = CreateWindow("late off-screen replay", kind: GpuWindowKind.X11);
        Open(late, "late off-screen replay", WindowManagerReply.Answers);
        late.WindowMode = WindowMode.BorderlessFullscreen;
        late.WindowMode = WindowMode.Windowed;
        late.MoveTo(5000, 5000);
        Assert.Equal((5000, 5000), (late.WindowX, late.WindowY));
    }
}
