using System;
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
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(50, 50), window);
        if (monitor != 0) return;

        // Saved after a size was chosen in a menu, only the monitor's origin is left of the fullscreen bounds.
        window.ApplyDisplay(new DisplaySettings(PresentMode.Vsync, 0, mode, 1280, 720, x, y));
        window.WindowMode = WindowMode.Windowed;
        AssertBounds((50, 50, 1280, 720), window);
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
