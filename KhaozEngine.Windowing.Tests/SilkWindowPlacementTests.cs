using System;
using KhaozEngine.Gpu;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

public sealed class SilkWindowPlacementTests
{
    [Theory]
    [InlineData("normal", WindowMode.BorderlessFullscreen)]
    [InlineData("normal", WindowMode.ExclusiveFullscreen)]
    [InlineData("maximized", WindowMode.BorderlessFullscreen)]
    [InlineData("minimized", WindowMode.BorderlessFullscreen)]
    [InlineData("minimized from maximized", WindowMode.BorderlessFullscreen)]
    public void A_window_returns_from_fullscreen_to_where_the_player_left_it(string state, WindowMode mode)
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        foreach (var (x, y) in new[] { (200, 150), (320, 90) })
        {
            host.Drag(x, y);
            if (state.EndsWith("maximized", StringComparison.Ordinal)) host.Maximize();
            if (state.StartsWith("minimized", StringComparison.Ordinal)) host.Minimize();
            window.WindowMode = mode;
            AssertBounds(Covered(0, mode), window);
            window.WindowMode = WindowMode.Windowed;
            AssertBounds(At(x, y), window);
        }

        // Windowed mode again is no trip, so it leaves the window where the player has moved it.
        host.Drag(400, 200);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(400, 200), window);
        // From one fullscreen mode to the other the place stays known.
        window.WindowMode = WindowMode.BorderlessFullscreen;
        window.WindowMode = WindowMode.ExclusiveFullscreen;
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(400, 200), window);
    }

    [Fact]
    public void Whoever_changed_the_window_last_decides_where_it_returns_to()
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        window.MoveTo(200, 150);
        ReturnsThroughBorderless(At(200, 150), window);
        host.Drag(320, 90);
        ReturnsThroughBorderless(At(320, 90), window);

        window.ApplyDisplay(window.CurrentDisplay with { X = 260, Y = 180 });
        window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30 });
        ReturnsThroughBorderless(At(260, 180), window);
        host.Drag(320, 90);
        ReturnsThroughBorderless(At(320, 90), window);

        window.MoveToMonitor(1);
        ReturnsThroughBorderless(Centred(1), window);
        host.Drag(320, 90);
        ReturnsThroughBorderless(At(320, 90), window);

        window.WindowMode = WindowMode.BorderlessFullscreen;
        window.MoveTo(200, 150);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(200, 150), window);
    }

    [Theory]
    [InlineData(WindowMode.BorderlessFullscreen)]
    [InlineData(WindowMode.ExclusiveFullscreen)]
    public void A_window_returns_from_fullscreen_with_the_size_the_player_gave_it(WindowMode mode)
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        window.Resize(1280, 720);
        window.MoveTo(200, 150);
        host.Stretch(800, 600);
        window.WindowMode = mode;
        window.WindowMode = WindowMode.Windowed;
        AssertBounds((200, 150, 800, 600), window);
    }

    [Theory]
    [InlineData(WindowMode.BorderlessFullscreen)]
    [InlineData(WindowMode.ExclusiveFullscreen)]
    public void Bounds_asked_for_in_fullscreen_are_the_players_to_change_after_it(WindowMode mode)
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        window.WindowMode = mode;
        window.MoveTo(200, 150);
        window.Resize(800, 600);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds((200, 150, 800, 600), window);
        host.Drag(320, 90);
        host.Stretch(500, 400);
        ReturnsThroughBorderless((320, 90, 500, 400), window);
    }

    [Theory]
    [InlineData(WindowMode.BorderlessFullscreen, false)]
    [InlineData(WindowMode.BorderlessFullscreen, true)]
    [InlineData(WindowMode.ExclusiveFullscreen, false)]
    [InlineData(WindowMode.ExclusiveFullscreen, true)]
    public void A_window_whose_monitor_went_during_fullscreen_returns_to_one_that_is_there(WindowMode mode, bool asked)
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        // Twenty points of it are on the monitor, and that is where the player left it.
        host.Drag(-620, 150);
        window.WindowMode = mode;
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(-620, 150), window);

        if (!asked) host.Drag(2000, 100);
        window.WindowMode = mode;
        if (asked) window.MoveTo(2000, 100);
        host.RemoveSecondMonitor();
        AssertReports(mode, At(2000, 100), window);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(1280, 100), window);
        AssertReports(WindowMode.Windowed, At(1280, 100), window);
        host.Drag(320, 90);
        ReturnsThroughBorderless(At(320, 90), window);
        // In windowed mode a game can put its window anywhere.
        window.MoveTo(5000, 5000);
        AssertBounds(At(5000, 5000), window);
    }

    // Exclusive fullscreen leaves a maximized window as it is, so its normal bounds never show again.
    [Fact]
    public void The_loop_follows_the_player_from_turn_to_turn()
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        host.Turns.Enqueue(() => { });
        host.Turns.Enqueue(() => { host.Drag(320, 90); host.Stretch(800, 600); });
        host.Turns.Enqueue(() => host.Maximize());
        window.Run(_ =>
        {
            if (host.Turns.Count > 0) return;
            window.WindowMode = WindowMode.ExclusiveFullscreen;
            window.WindowMode = WindowMode.Windowed;
            AssertBounds((320, 90, 800, 600), window);
            window.Close();
        });
        Assert.False(window.Exists);
    }

    [Fact]
    public void A_Wayland_window_keeps_its_size_and_is_not_asked_for_its_place()
    {
        var host = new SilkPlacementHost { Kind = GpuWindowKind.Wayland };
        using var window = host.Open();
        host.Turns.Enqueue(() => { });
        host.Turns.Enqueue(() => host.Stretch(800, 600));
        host.Turns.Enqueue(() => host.Maximize());
        window.Run(_ =>
        {
            if (host.Turns.Count > 0) return;
            window.WindowMode = WindowMode.ExclusiveFullscreen;
            window.WindowMode = WindowMode.Windowed;
            Assert.Equal((800, 600), (window.WindowWidth, window.WindowHeight));
            window.Close();
        });
        Assert.False(window.Exists);
    }

    [Fact]
    public void A_request_answered_late_is_where_the_window_goes()
    {
        var host = new SilkPlacementHost { Kind = GpuWindowKind.X11 };
        using var window = host.Open();
        host.AnswersLate = true;
        window.MoveTo(320, 90);
        window.Resize(800, 600);
        window.ServiceWindow();
        AssertReports(WindowMode.Windowed, (320, 90, 800, 600), window);
        window.WindowMode = WindowMode.BorderlessFullscreen;
        AssertReports(WindowMode.BorderlessFullscreen, (320, 90, 800, 600), window);
        host.Answer();
        window.WindowMode = WindowMode.Windowed;
        AssertBounds((320, 90, 800, 600), window);
    }

    [Fact]
    public void A_restored_window_that_still_looks_maximized_is_not_read()
    {
        var host = new SilkPlacementHost { Kind = GpuWindowKind.X11 };
        using var window = host.Open();
        host.Drag(200, 150);
        window.ServiceWindow();
        host.Maximize();
        window.ServiceWindow();
        host.AnswersLate = true;
        host.Restore();
        window.ServiceWindow();
        AssertReports(WindowMode.Windowed, At(200, 150), window);
        host.Answer();
        SilkPlacementHost.Settle(window);
        AssertReports(WindowMode.Windowed, At(200, 150), window);
    }

    // No event tells that the time to answer is over, and once maximized the window never shows these bounds again.
    [Fact]
    public void The_loop_takes_over_a_late_answer_when_its_time_is_over()
    {
        var host = new SilkPlacementHost { Kind = GpuWindowKind.X11 };
        using var window = host.Open();
        host.Turns.Enqueue(() => window.MoveTo(200, 10));
        host.Turns.Enqueue(() => { host.Drag(200, 40); host.Stretch(800, 600); });
        for (int turn = 0; turn < 10; turn++) host.Turns.Enqueue(() => { });
        host.Turns.Enqueue(() => host.Maximize());
        window.Run(_ =>
        {
            if (host.Turns.Count > 0) return;
            window.WindowMode = WindowMode.ExclusiveFullscreen;
            AssertReports(WindowMode.ExclusiveFullscreen, (200, 40, 800, 600), window);
            window.Close();
        });
        Assert.False(window.Exists);
    }

    // GLFW places a window by its content, so a window beside its place was put there.
    [Fact]
    public void A_window_put_beside_its_place_is_not_asked_again()
    {
        var host = new SilkPlacementHost { Kind = GpuWindowKind.X11 };
        using var window = host.Open();
        window.MoveTo(200, 10);
        host.Drag(200, 40);
        AssertReports(WindowMode.Windowed, At(200, 10), window);
        SilkPlacementHost.Settle(window);
        AssertReports(WindowMode.Windowed, At(200, 40), window);
        AssertBounds(At(200, 40), window);
        host.Drag(320, 90);
        window.ServiceWindow();
        AssertReports(WindowMode.Windowed, At(320, 90), window);
    }

    [Fact]
    public void A_maximized_window_keeps_the_size_it_is_restored_to()
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        host.Maximize();
        var maximized = window.CurrentDisplay;
        Assert.Equal((window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight),
            (maximized.X, maximized.Y, maximized.Width, maximized.Height));
        window.ApplyDisplay(maximized with { FrameCapHz = 30 });
        Assert.Equal(HostWindowState.Maximized, window.HostState.State);
        window.WindowMode = WindowMode.ExclusiveFullscreen;
        AssertReports(WindowMode.ExclusiveFullscreen, At(50, 50), window);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(50, 50), window);
    }

    // The monitor's centre is the one for the windowed size, not for the size that covers it.
    [Theory]
    [InlineData(WindowMode.BorderlessFullscreen)]
    [InlineData(WindowMode.ExclusiveFullscreen)]
    public void A_monitor_chosen_in_fullscreen_centres_the_windowed_size(WindowMode mode)
    {
        using var window = new SilkPlacementHost().Open();
        window.WindowMode = mode;
        window.MoveToMonitor(1);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(Centred(1), window);
    }

    [Theory]
    [InlineData("apply")]
    [InlineData("apply maximized")]
    [InlineData("apply minimized")]
    [InlineData("apply borderless")]
    [InlineData("ensure visible")]
    [InlineData("ensure visible minimized")]
    [InlineData("revert")]
    public void The_windows_own_position_handed_back_is_not_one_the_game_set(string request)
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        if (request != "revert") window.MoveTo(500, 400);
        host.Drag(200, 150);
        if (request.EndsWith("maximized", StringComparison.Ordinal)) host.Maximize();
        if (request.EndsWith("minimized", StringComparison.Ordinal)) host.Minimize();
        var shown = window.CurrentDisplay;
        switch (request)
        {
            case "apply borderless":
                window.ApplyDisplay(shown with { WindowMode = WindowMode.BorderlessFullscreen });
                break;
            case "revert":
                window.WindowMode = WindowMode.BorderlessFullscreen;
                window.ApplyDisplay(shown);
                break;
            case "ensure visible" or "ensure visible minimized":
                window.EnsureVisible();
                break;
            default:
                // The size is chosen in a menu, and the position is the one the snapshot was read with.
                window.ApplyDisplay(shown with { Width = 640, Height = 480 });
                break;
        }
        ReturnsThroughBorderless(At(200, 150), window);

        host.Drag(320, 90);
        ReturnsThroughBorderless(At(320, 90), window);
    }

    // The window's own position is a request once it, or the new size beside it, would leave the window off the monitor.
    [Fact]
    public void A_window_that_would_be_off_the_monitor_is_moved_back()
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        host.Drag(-620, 150);
        window.EnsureVisible();
        AssertBounds(At(0, 150), window);

        host.Drag(-560, 150);
        window.ApplyDisplay(window.CurrentDisplay with { FrameCapHz = 30 });
        AssertBounds(At(-560, 150), window);
        window.ApplyDisplay(window.CurrentDisplay with { Width = 500, Height = 400 });
        AssertBounds((0, 150, 500, 400), window);
    }

    [Fact]
    public void A_maximized_window_returns_to_where_it_was_last_seen()
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        // The restore of a maximized window is not answered in time, so its normal bounds never show.
        host.Drag(2000, 100);
        window.ServiceWindow();
        host.Maximize();
        host.AnswersLate = true;
        window.WindowMode = WindowMode.BorderlessFullscreen;
        host.Answer();
        Assert.Equal(HostWindowState.Normal, window.HostState.State);
        AssertBounds(Covered(1, WindowMode.BorderlessFullscreen), window);
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(2000, 100), window);

        // Exclusive fullscreen leaves a maximized window as it is.
        host.Drag(200, 150);
        window.ServiceWindow();
        host.Maximize();
        window.WindowMode = WindowMode.ExclusiveFullscreen;
        window.WindowMode = WindowMode.BorderlessFullscreen;
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(200, 150), window);
    }

    // Its bounds are then those of the window that left fullscreen, but the player has moved it since.
    [Theory]
    [InlineData("minimized", WindowMode.BorderlessFullscreen)]
    [InlineData("maximized without a title bar", WindowMode.BorderlessFullscreen)]
    [InlineData("maximized without a title bar", WindowMode.ExclusiveFullscreen)]
    public void A_window_that_looks_as_it_did_in_fullscreen_keeps_no_older_place(string state, WindowMode mode)
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        host.Drag(200, 150);
        window.WindowMode = WindowMode.BorderlessFullscreen;
        if (state == "minimized") host.Minimize();
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(200, 150), window);

        host.Drag(320, 90);
        window.ServiceWindow();
        if (state == "minimized") host.Minimize();
        else host.Maximize(titled: false);
        window.WindowMode = mode;
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(320, 90), window);
    }

    // The window manager answers after the call, so the window still has its old size when the position is checked.
    [Fact]
    public void A_position_is_checked_with_the_size_asked_for_beside_it()
    {
        var host = new SilkPlacementHost();
        using var window = host.Open();
        host.AnswersLate = true;
        window.ApplyDisplay(window.CurrentDisplay with { X = -700, Y = 150, Width = 1200, Height = 800 });
        host.Answer();
        AssertBounds((-700, 150, 1200, 800), window);
    }

    [Fact]
    public void A_window_still_on_its_way_back_keeps_the_place_it_is_going_to()
    {
        var host = new SilkPlacementHost { Kind = GpuWindowKind.X11 };
        using var window = host.Open();
        host.Drag(200, 150);
        window.WindowMode = WindowMode.BorderlessFullscreen;
        host.AnswersLate = true;
        window.WindowMode = WindowMode.Windowed;
        window.WindowMode = WindowMode.BorderlessFullscreen;
        host.Answer();
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(At(200, 150), window);
    }

    static void ReturnsThroughBorderless((int X, int Y, int Width, int Height) expected, AppWindow window)
    {
        window.WindowMode = WindowMode.BorderlessFullscreen;
        window.WindowMode = WindowMode.Windowed;
        AssertBounds(expected, window);
    }

    internal static (int X, int Y, int Width, int Height) At(int x, int y) => (x, y, 640, 480);

    // Silk's borderless window covers the work area, and its exclusive one the whole monitor.
    internal static (int X, int Y, int Width, int Height) Covered(int monitor, WindowMode mode)
    {
        var (full, work) = SilkPlacementHost.Monitors[monitor];
        var bounds = mode == WindowMode.ExclusiveFullscreen ? full : work;
        return (bounds.Origin.X, bounds.Origin.Y, bounds.Size.X, bounds.Size.Y);
    }

    internal static (int X, int Y, int Width, int Height) Centred(int monitor)
    {
        var (x, y, width, height) = Covered(monitor, WindowMode.BorderlessFullscreen);
        var centre = WindowPlacement.CenterOn(new MonitorInfo(monitor, "", x, y, width, height), 640, 480);
        return At(centre.X, centre.Y);
    }

    internal static void AssertReports(WindowMode mode, (int X, int Y, int Width, int Height) expected, AppWindow window)
    {
        var reported = window.CurrentDisplay;
        Assert.Equal((mode, expected), (reported.WindowMode, (reported.X, reported.Y, reported.Width, reported.Height)));
    }

    internal static void AssertBounds((int X, int Y, int Width, int Height) expected, AppWindow window) =>
        Assert.Equal(expected, (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight));
}
