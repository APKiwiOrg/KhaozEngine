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
    bool _ownPosition;
    bool _borderless;

    public Vector2D<int> Size { get; set; }
    /// <summary>The position the game set, or the window's own while it is out of windowed mode. Null while neither is known.</summary>
    public Vector2D<int>? Position { get; private set; }
    /// <summary>A position read from the window, which holds for one trip out of windowed mode.</summary>
    public Vector2D<int>? OwnPosition => _ownPosition ? Position : null;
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
        (Position, _ownPosition, PositionFrom) = (newPosition, false, from);
        Monitor = keepsMonitor && Monitor is { } monitor ? monitor with { Centres = false } : null;
    }

    public void AskOwnBounds(Vector2D<int>? size, Vector2D<int>? position)
    {
        if (size.HasValue && (size != Size || SizeFrom != OwedSource.None)) SizeFrom = OwedSource.Window;
        if (position.HasValue && (position != Position || PositionFrom != OwedSource.None)) PositionFrom = OwedSource.Window;
    }

    /// <summary>Lets go of the set position for the one the window has, which counts as nobody's request.</summary>
    public void HandBackPosition(Vector2D<int> position)
    {
        if (position != Position) (Position, _ownPosition) = (null, false);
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

    /// <summary>Ends the last trip out of windowed mode, because the player can have moved the window since.</summary>
    public void EndTrip()
    {
        // A window that still covers the display it left is on its way to that place.
        if (_leftDisplay.HasValue) return;
        if (_ownPosition) (Position, _ownPosition) = (null, false);
        _borderless = false;
    }

    /// <summary>Takes the window's own position for this trip, unless the game set one or borderless has replaced it.</summary>
    public void KeepOwnPosition(Vector2D<int> size, Vector2D<int> position)
    {
        if (Position is null && !_borderless && !IsLeavingFullscreen(size, position)) (Position, _ownPosition) = (position, true);
    }

    public void CoverDisplay() => _borderless = true;

    /// <summary>Where windowed mode puts the window, or null to leave that to the system.</summary>
    public Vector2D<int>? WindowedPosition((int X, int Y, int W, int H) display)
    {
        // Nobody else puts a borderless window back, and its title bar would stay above the display.
        if (Position.HasValue || !_borderless || display.W <= 0 || display.H <= 0) return Position;
        var (x, y) = WindowPlacement.CenterOn(new MonitorInfo(0, "", display.X, display.Y, display.W, display.H), Size.X, Size.Y);
        return new(x, y);
    }

    public void LeaveFullscreen(Vector2D<int> coveredSize, Vector2D<int> coveredPosition) =>
        _leftDisplay = (coveredSize, coveredPosition);

    /// <summary>Stops waiting for a window that has gone on from its return, to a maximized or minimized state.</summary>
    public void ForgetExit() => _leftDisplay = null;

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
        if (PositionFrom != OwedSource.Window) return;
        if (position != Position) (Position, _ownPosition) = (position, true);
        PositionFrom = OwedSource.None;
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
