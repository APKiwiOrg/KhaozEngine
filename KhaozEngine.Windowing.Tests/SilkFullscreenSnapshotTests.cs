using System;
using KhaozEngine.Gpu;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.SilkWindowPlacementTests;

namespace KhaozEngine.Tests.Windowing;

public sealed class SilkFullscreenSnapshotTests
{
    [Theory]
    [InlineData(WindowMode.BorderlessFullscreen, WindowMode.BorderlessFullscreen)]
    [InlineData(WindowMode.ExclusiveFullscreen, WindowMode.ExclusiveFullscreen)]
    [InlineData(WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen)]
    [InlineData(WindowMode.ExclusiveFullscreen, WindowMode.BorderlessFullscreen)]
    [InlineData(WindowMode.BorderlessFullscreen, WindowMode.Windowed)]
    [InlineData(WindowMode.ExclusiveFullscreen, WindowMode.Windowed)]
    public void A_snapshot_read_in_fullscreen_keeps_the_windowed_bounds(WindowMode mode, WindowMode next)
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        host.Drag(200, 150);
        window.WindowMode = mode;
        window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30, WindowMode = next });
        Assert.Equal(next, window.WindowMode);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(200, 150), window);

        // A size changed in the snapshot is a request, the origin beside it is not.
        window.WindowMode = mode;
        window.ApplyDisplay(window.CurrentDisplay with { WindowMode = next, Width = 1600, Height = 900 });
        window.WindowMode = WindowMode.Windowed;
        AssertBounds((200, 150, 1600, 900), window);

        // A panel can hold a fullscreen window off its monitor's edge.
        window.Resize(640, 480);
        window.WindowMode = mode;
        host.Drag(0, 24);
        window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 60, WindowMode = next });
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(200, 150), window);
    }

    [Theory]
    [InlineData(WindowMode.BorderlessFullscreen, 0)]
    [InlineData(WindowMode.BorderlessFullscreen, 1)]
    [InlineData(WindowMode.ExclusiveFullscreen, 0)]
    [InlineData(WindowMode.ExclusiveFullscreen, 1)]
    public void A_snapshot_saved_in_fullscreen_keeps_the_windowed_bounds_of_the_next_launch(WindowMode mode, int monitor)
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        var (x, y, width, height) = Covered(monitor, mode);
        window.ApplyDisplay(new DisplaySettings(PresentMode.Vsync, 0, mode, width, height, x, y));
        window.EnsureVisible();
        Assert.Equal(mode, window.WindowMode);
        AssertBounds(Covered(monitor, mode), window);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(50, 50), window);
        if (monitor == 1)
        {
            // A windowed place on a corner of the other monitor is a place, not its fullscreen bounds.
            var (full, work) = SilkPlacementHost.Monitors[monitor];
            foreach (var corner in new[] { full.Origin, work.Origin })
            {
                using var next = new SilkPlacementHost().Open();
                next.ApplyDisplay(new DisplaySettings(PresentMode.Vsync, 0, mode, 640, 480, corner.X, corner.Y));
                next.WindowMode = WindowMode.Windowed;
                AssertBounds(At(corner.X, corner.Y), next);
            }
            return;
        }

        // Saved after a size was chosen in a menu, only the monitor's origin is left of the fullscreen bounds.
        window.ApplyDisplay(new DisplaySettings(PresentMode.Vsync, 0, mode, 1280, 720, x, y));
        window.WindowMode = WindowMode.Windowed;
        AssertBounds((50, 50, 1280, 720), window);
    }

    [Theory]
    [InlineData(WindowMode.BorderlessFullscreen)]
    [InlineData(WindowMode.ExclusiveFullscreen)]
    public void A_snapshot_moves_only_a_windowed_window_to_a_connected_monitor(WindowMode mode)
    {
        var (x, y, width, height) = Covered(1, mode);
        var onSecond = new DisplaySettings(PresentMode.Vsync, 0, mode, width, height, x, y);

        var other = mode == WindowMode.BorderlessFullscreen ? WindowMode.ExclusiveFullscreen : WindowMode.BorderlessFullscreen;
        using (var full = new SilkPlacementHost().Open())
        {
            full.WindowMode = mode;
            full.ApplyDisplay(onSecond with { WindowMode = other });
            AssertBounds(Covered(0, other), full);
        }

        // No window is moved on Wayland, so a saved place picks no monitor there.
        using (var unplaced = new SilkPlacementHost { Kind = GpuWindowKind.Wayland, GivesPosition = true }.Open())
        {
            unplaced.ApplyDisplay(onSecond);
            var shown = Covered(0, mode);
            Assert.Equal((shown.Width, shown.Height), (unplaced.WindowWidth, unplaced.WindowHeight));
        }

        using var window = new SilkPlacementHost().Open();
        window.MoveToMonitor(1);
        // A place on no monitor picks none, and each mode gets one that is nearest to the monitor it must not take.
        int beyond = mode == WindowMode.BorderlessFullscreen ? -5000 : 9000;
        window.ApplyDisplay(onSecond with { X = beyond, Y = 50, Width = 640, Height = 480 });
        AssertBounds(Covered(mode == WindowMode.BorderlessFullscreen ? 1 : 0, mode), window);
    }

    [Theory]
    [InlineData(WindowMode.BorderlessFullscreen)]
    [InlineData(WindowMode.ExclusiveFullscreen)]
    public void The_launch_monitor_outranks_the_monitor_of_a_snapshot(WindowMode mode)
    {
        using var window = new SilkPlacementHost().Open();
        window.InitialMonitor = InitialMonitor.At(1);
        var (x, y, width, height) = Covered(0, mode);
        window.ApplyDisplay(new DisplaySettings(PresentMode.Vsync, 0, mode, width, height, x, y));
        AssertBounds(Covered(1, mode), window);
        window.ApplyLaunchPlacement();
        AssertBounds(Covered(1, mode), window);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(Centred(1), window);
    }

    [Theory]
    [InlineData(WindowMode.BorderlessFullscreen, false)]
    [InlineData(WindowMode.ExclusiveFullscreen, false)]
    [InlineData(WindowMode.BorderlessFullscreen, true)]
    [InlineData(WindowMode.ExclusiveFullscreen, true)]
    public void A_snapshot_saved_in_fullscreen_carries_the_windowed_bounds_to_the_next_launch(WindowMode mode, bool minimized)
    {
        var last = new SilkPlacementHost();
        using var closing = last.Open();
        closing.MoveTo(90, 70);
        last.Drag(200, 150);
        last.Stretch(800, 600);
        closing.WindowMode = mode;
        if (minimized) last.Minimize();
        var saved = closing.CurrentDisplay;
        AssertReports(mode, (200, 150, 800, 600), closing);

        using var window = new SilkPlacementHost().Open();
        window.ApplyDisplay(saved);
        window.EnsureVisible();
        AssertBounds(Covered(0, mode), window);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds((200, 150, 800, 600), window);
    }

    // Windows reports a minimized window far off every monitor and without a size.
    [Theory]
    [InlineData(WindowMode.BorderlessFullscreen)]
    [InlineData(WindowMode.ExclusiveFullscreen)]
    public void A_snapshot_read_while_fullscreen_is_minimized_keeps_the_windowed_bounds(WindowMode mode)
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        host.Drag(200, 150);
        foreach (var (width, height) in new[] { (0, 0), (1280, 720) })
        {
            window.WindowMode = mode;
            host.Minimize();
            var shown = window.CurrentDisplay;
            window.ApplyDisplay(width == 0 ? shown with { FrameCapHz = 30 } : shown with { Width = width, Height = height });
            host.Restore();
            AssertBounds(Covered(0, mode), window);
            window.WindowMode = WindowMode.Windowed;
            AssertBounds(width == 0 ? At(200, 150) : (200, 150, width, height), window);
        }
    }

    [Theory]
    [InlineData(WindowMode.Windowed)]
    [InlineData(WindowMode.BorderlessFullscreen)]
    [InlineData(WindowMode.ExclusiveFullscreen)]
    public void A_snapshot_saved_while_minimized_keeps_the_windowed_bounds_of_the_next_launch(WindowMode mode)
    {
        var last = new SilkPlacementHost();
        using var closing = last.Open();
        closing.WindowMode = mode;
        last.Minimize();
        var saved = closing.CurrentDisplay;

        using var window = new SilkPlacementHost().Open();
        window.ApplyDisplay(saved);
        window.EnsureVisible();
        Assert.Equal(mode, window.WindowMode);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(50, 50), window);
    }

    // A menu that offers the monitor's own size sends it without a position or with the windowed one.
    [Theory]
    [InlineData(WindowMode.BorderlessFullscreen, false)]
    [InlineData(WindowMode.ExclusiveFullscreen, false)]
    [InlineData(WindowMode.BorderlessFullscreen, true)]
    [InlineData(WindowMode.ExclusiveFullscreen, true)]
    public void A_windowed_size_as_large_as_the_monitor_is_a_request(WindowMode mode, bool launch)
    {
        var (_, _, width, height) = Covered(0, mode);
        foreach (var (x, y) in new[] { (DisplaySettings.PositionUnspecified, DisplaySettings.PositionUnspecified), (260, 180) })
        {
            using var window = new SilkPlacementHost().Open();
            if (!launch) window.WindowMode = mode;
            window.ApplyDisplay(new DisplaySettings(PresentMode.Vsync, 0, mode, width, height, x, y));
            window.WindowMode = WindowMode.Windowed;
            AssertBounds(x == 260 ? (x, y, width, height) : (50, 50, width, height), window);
        }
    }

    [Theory]
    [InlineData(WindowMode.BorderlessFullscreen)]
    [InlineData(WindowMode.ExclusiveFullscreen)]
    public void Resize_and_MoveTo_in_fullscreen_are_requests_whatever_their_values(WindowMode mode)
    {
        using var window = new SilkPlacementHost().Open();
        window.WindowMode = mode;
        var covered = Covered(0, mode);
        window.Resize(covered.Width, covered.Height);
        window.MoveTo(covered.X, covered.Y);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(covered, window);
    }

    [Theory]
    [InlineData(WindowMode.BorderlessFullscreen)]
    [InlineData(WindowMode.ExclusiveFullscreen)]
    public void A_position_asked_for_in_fullscreen_is_kept_visible_at_the_windowed_size(WindowMode mode)
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        host.Drag(200, 150);
        window.WindowMode = mode;
        window.EnsureVisible();
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(200, 150), window);

        // A window as large as the monitor would still show at the first place, and go elsewhere from the second.
        foreach (var (place, expected) in new (Action<AppWindow>, (int, int, int, int))[]
        {
            (shown => { shown.MoveTo(-900, 150); shown.EnsureVisible(); }, At(0, 150)),
            (shown => shown.ApplyDisplay(shown.CurrentDisplay with { X = 200, Y = 1020, Width = 0, Height = 0 }), At(200, 560)),
        })
        {
            window.MoveTo(200, 150);
            window.WindowMode = mode;
            place(window);
            window.WindowMode = WindowMode.Windowed;
            AssertBounds(expected, window);
        }
    }
}
