using Silk.NET.Maths;

namespace KhaozEngine.Windowing;

/// <summary>Where a windowed size or position that the window does not have yet comes from.</summary>
internal enum OwedSource
{
    None,
    /// <summary>A request made while the window was minimized.</summary>
    Return,
    /// <summary>A request that fullscreen keeps for its exit.</summary>
    FullscreenExit,
    /// <summary>The window itself, once it is restored, because its bounds can be those of a maximized window.</summary>
    Window,
}

/// <summary>A display the window goes to, and whether its centre becomes the windowed position.</summary>
internal readonly record struct OwedMonitor(uint Display, bool Centres);

/// <summary>What a minimized window takes when it returns.</summary>
internal readonly record struct WaitingRequest(
    WindowMode? Mode, OwedMonitor? Monitor, Vector2D<int>? Size, Vector2D<int>? Position);

/// <summary>The bounds a window has in windowed mode, and everything it was asked for and has not taken yet.</summary>
internal sealed class OwedPlacement
{
    (Vector2D<int> Size, Vector2D<int> Position)? _leftDisplay;
    bool _applies;

    public Vector2D<int> Size { get; set; }
    /// <summary>Null until a position is asked for, which leaves the window where the system put it.</summary>
    public Vector2D<int>? Position { get; set; }
    public OwedSource SizeFrom { get; set; }
    public OwedSource PositionFrom { get; set; }
    public WindowMode? Mode { get; set; }
    public OwedMonitor? Monitor { get; private set; }

    public bool Waits => Mode.HasValue || Monitor.HasValue ||
        SizeFrom == OwedSource.Return || PositionFrom == OwedSource.Return;

    public bool ComesFromWindow => SizeFrom == OwedSource.Window || PositionFrom == OwedSource.Window;

    public Vector2D<int>? SizeForExit => SizeFrom == OwedSource.FullscreenExit ? Size : null;
    public Vector2D<int>? PositionForExit => PositionFrom == OwedSource.FullscreenExit ? Position : null;

    public void Ask(Vector2D<int>? size, Vector2D<int>? position, OwedSource from, bool keepsMonitor)
    {
        if (size is { } newSize) (Size, SizeFrom) = (newSize, from);
        if (position is not { } newPosition) return;
        (Position, PositionFrom) = (newPosition, from);
        Monitor = keepsMonitor && Monitor is { } monitor ? monitor with { Centres = false } : null;
    }

    public void AskOwnBounds(Vector2D<int>? size, Vector2D<int>? position)
    {
        if (size.HasValue && (size != Size || SizeFrom != OwedSource.None)) SizeFrom = OwedSource.Window;
        if (position.HasValue && (position != Position || PositionFrom != OwedSource.None)) PositionFrom = OwedSource.Window;
    }

    public void AskMonitor(uint display) => Monitor = new(display, Centres: true);

    public WaitingRequest TakeWaiting()
    {
        var waiting = new WaitingRequest(Mode, Monitor,
            SizeFrom == OwedSource.Return ? Size : null, PositionFrom == OwedSource.Return ? Position : null);
        (Mode, Monitor) = (null, null);
        if (SizeFrom == OwedSource.Return) SizeFrom = OwedSource.None;
        if (PositionFrom == OwedSource.Return) PositionFrom = OwedSource.None;
        _applies = true;
        return waiting;
    }

    public void FinishWaiting() => _applies = false;

    public void FollowWindow()
    {
        if (SizeFrom == OwedSource.None) SizeFrom = OwedSource.Window;
        if (PositionFrom == OwedSource.None) PositionFrom = OwedSource.Window;
    }

    public void LeaveFullscreen(Vector2D<int> displaySize, Vector2D<int> displayPosition) =>
        _leftDisplay = (displaySize, displayPosition);

    // X11 reports the end of fullscreen before the new bounds, so a window that still covers the display is not back yet.
    public bool IsLeavingFullscreen(Vector2D<int> size, Vector2D<int> position) => (size, position) == _leftDisplay;

    public void ReadWindow(Vector2D<int> size, Vector2D<int> position)
    {
        if (IsLeavingFullscreen(size, position)) return;
        if (SizeFrom == OwedSource.Window)
        {
            if (size.X > 0 && size.Y > 0) Size = size;
            SizeFrom = OwedSource.None;
        }
        if (PositionFrom == OwedSource.Window) (Position, PositionFrom) = (position, OwedSource.None);
    }

    public void ForgetWindow()
    {
        if (SizeFrom == OwedSource.Window) SizeFrom = OwedSource.None;
        if (PositionFrom == OwedSource.Window) PositionFrom = OwedSource.None;
    }

    public void SettleExit(Vector2D<int> size, Vector2D<int> position)
    {
        // The window can be where a kept bound wants it only until the request that still waits moves it.
        if (Waits || _applies) return;
        if (!IsLeavingFullscreen(size, position)) _leftDisplay = null;
        if (SizeForExit == size) SizeFrom = OwedSource.None;
        if (PositionForExit == position) PositionFrom = OwedSource.None;
    }
}
