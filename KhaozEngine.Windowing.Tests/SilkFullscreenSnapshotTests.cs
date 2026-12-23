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

        // A window as wide as the monitor would still show there.
        foreach (Action<AppWindow> place in new Action<AppWindow>[]
        {
            shown => shown.ApplyDisplay(shown.CurrentDisplay with { X = -900, Y = 150 }),
            shown => { shown.MoveTo(-900, 150); shown.EnsureVisible(); },
        })
        {
            window.MoveTo(200, 150);
            window.WindowMode = mode;
            place(window);
            window.WindowMode = WindowMode.Windowed;
            AssertBounds(At(0, 150), window);
        }
    }
}
