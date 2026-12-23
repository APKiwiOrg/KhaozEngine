using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

public sealed class SnapshotBoundsTests
{
    static readonly (int X, int Y, int Width, int Height) Main = (0, 0, 1920, 1080);
    static readonly (int X, int Y, int Width, int Height) Side = (1920, 200, 1600, 900);
    const int None = DisplaySettings.PositionUnspecified;

    [Theory]
    [InlineData(WindowMode.Windowed, WindowMode.Windowed, 0, 0, 1920, 1080, true, true)]
    [InlineData(WindowMode.Windowed, WindowMode.Windowed, None, None, 0, 0, false, false)]
    [InlineData(WindowMode.BorderlessFullscreen, WindowMode.BorderlessFullscreen, 0, 0, 1920, 1080, false, false)]
    [InlineData(WindowMode.BorderlessFullscreen, WindowMode.Windowed, 0, 0, 1920, 1080, false, false)]
    [InlineData(WindowMode.Windowed, WindowMode.ExclusiveFullscreen, 0, 0, 1920, 1080, false, false)]
    [InlineData(WindowMode.BorderlessFullscreen, WindowMode.Windowed, 0, 0, 1600, 900, true, false)]
    [InlineData(WindowMode.BorderlessFullscreen, WindowMode.Windowed, 60, 40, 1920, 1080, true, true)]
    [InlineData(WindowMode.BorderlessFullscreen, WindowMode.BorderlessFullscreen, None, None, 1920, 1080, true, false)]
    [InlineData(WindowMode.BorderlessFullscreen, WindowMode.Windowed, None, None, 1280, 720, true, false)]
    [InlineData(WindowMode.Windowed, WindowMode.BorderlessFullscreen, 1920, 200, 1600, 900, false, false)]
    [InlineData(WindowMode.Windowed, WindowMode.BorderlessFullscreen, 1920, 200, 1280, 720, true, true)]
    [InlineData(WindowMode.Windowed, WindowMode.BorderlessFullscreen, 1980, 240, 1600, 900, true, true)]
    [InlineData(WindowMode.Windowed, WindowMode.Windowed, -32000, -32000, 0, 0, false, false)]
    [InlineData(WindowMode.BorderlessFullscreen, WindowMode.Windowed, -32000, -32000, 0, 0, false, false)]
    [InlineData(WindowMode.Windowed, WindowMode.Windowed, -32000, -32000, 1280, 720, true, true)]
    [InlineData(WindowMode.Windowed, WindowMode.Windowed, 3519, 1099, 0, 0, false, true)]
    [InlineData(WindowMode.Windowed, WindowMode.Windowed, 3520, 1099, 0, 0, false, false)]
    [InlineData(WindowMode.Windowed, WindowMode.Windowed, 3519, 1100, 0, 0, false, false)]
    [InlineData(WindowMode.BorderlessFullscreen, WindowMode.Windowed, 200, 150, 0, 0, false, true)]
    public void Fullscreen_bounds_in_a_snapshot_are_no_request(WindowMode current, WindowMode mode,
        int x, int y, int width, int height, bool size, bool position)
    {
        var snapshot = new DisplaySettings(PresentMode.Vsync, 0, mode, width, height, x, y);
        Assert.Equal((size, position), SnapshotBounds.Asked(snapshot, current, [Main], [Main, Side]));
    }

    [Theory]
    [InlineData(0, 0, 1280, 720, true)]
    [InlineData(-32000, -32000, 0, 0, false)]
    public void A_display_nobody_can_read_leaves_the_position_a_request(int x, int y, int width, int height, bool size)
    {
        var snapshot = new DisplaySettings(PresentMode.Vsync, 0, WindowMode.BorderlessFullscreen, width, height, x, y);
        Assert.Equal((size, true), SnapshotBounds.Asked(snapshot, WindowMode.Windowed, [(0, 0, 0, 0)], []));
    }
}
