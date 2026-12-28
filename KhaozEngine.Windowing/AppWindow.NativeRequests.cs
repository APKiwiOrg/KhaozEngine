using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using KhaozEngine.Gpu;
using Silk.NET.Maths;
using static KhaozEngine.Native.Interop.khaoz_platform_window_flag;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    /// <summary>A display the window goes to, and whether its centre becomes the windowed position.</summary>
    readonly record struct TargetDisplay(uint Id, bool Centres);

    /// <summary>What a window takes once it is neither minimized nor maximized. A windowed size or position waits in the bounds.</summary>
    struct WaitingPlan
    {
        public WindowMode? Mode;
        public TargetDisplay? Display;
        public bool RestoreAsked;
        public bool Repeats;

        public readonly bool Any => Mode.HasValue || Display.HasValue;
    }

    enum NativeRequest { None, Mode, Bounds, Display }

    readonly WindowedBounds _bounds = new();
    WaitingPlan _waiting;
    // What the window showed when a plan was applied that it has not answered yet, and the time it has left for that.
    (Vector2D<int> Size, Vector2D<int> Position) _shownBeforePlan;
    AnswerTime _planAnswer;
    // Whether that plan ended an exclusive fullscreen that began in windowed mode, so the system has the window's bounds too.
    bool _systemPutsBack;

    bool NativeWindowMinimized => HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_MINIMIZED);
    bool NativeWindowMaximized => HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_MAXIMIZED) &&
        !HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_FULLSCREEN);
    bool NativeWindowCanMove => WindowHandleKind != GpuWindowKind.Wayland;
    // A request made between the return and the next poll joins what waits, so the later one still wins.
    bool NativeRequestWaits => NativeWindowMinimized || _waiting.Any || (_windowMode == WindowMode.Windowed && _bounds.Owes);

    Vector2D<int> NativeSize => new(_nativeMetrics.bounds.width, _nativeMetrics.bounds.height);
    // SDL gives every Wayland window its display's origin.
    Vector2D<int> NativePosition => NativeWindowCanMove ? new(_nativeMetrics.bounds.x, _nativeMetrics.bounds.y) : _bounds.Position;

    void FollowNativeWindow()
    {
        bool fullscreen = HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_FULLSCREEN);
        if (_windowMode == WindowMode.Windowed && !fullscreen && !NativeWindowMinimized && !NativeWindowMaximized)
            _bounds.Follow(NativeSize, NativePosition, WindowClock());
        else _bounds.Elsewhere();
    }

    void RequestNativeBounds(Vector2D<int>? size, Vector2D<int>? position)
    {
        _planAnswer.Stop();
        TakeNativeBounds(size, position);
    }

    void TakeNativeBounds(Vector2D<int>? size, Vector2D<int>? position)
    {
        RefreshNativeFullscreen();
        if (!NativeWindowCanMove) position = null;
        if (size is null && position is null) return;
        bool windowed = WindowMode == WindowMode.Windowed;
        bool waits = !windowed || NativeRequestWaits;
        // Asked for the bounds it has, a maximized window stays as it is. A window that still answers can lose them again.
        if (_windowMode == WindowMode.Windowed && !_waiting.Any && !_bounds.Owes &&
            (!_bounds.Answers || _bounds.Wants(size, position)) &&
            (size ?? NativeSize) == NativeSize && (position ?? NativePosition) == NativePosition) return;

        _bounds.Ask(size, position);
        if (position.HasValue) _waiting.Display = windowed || _waiting.Display is not { } display ? null : display with { Centres = false };
        if (waits)
        {
            EndNativeWait(NativeRequest.Bounds);
            return;
        }
        RestoreMaximizedNativeWindow();
        SendNativeBounds();
    }

    /// <summary>Asks the window for the bounds it is owed.</summary>
    void SendNativeBounds()
    {
        KeepOwedBoundsVisible();
        try { SetOwedBounds(); }
        finally
        {
            // Interrupted by fullscreen, the bounds stay owed for its exit.
            if (_windowMode == WindowMode.Windowed) _bounds.Told(WindowClock());
            FollowNativeWindow();
        }
    }

    void KeepOwedBoundsVisible()
    {
        if (_bounds.OwesReturn && NativeWindowCanMove) _bounds.KeepVisible(EnumerateNativeMonitors());
    }

    void SetOwedBounds()
    {
        var (size, position) = (_bounds.OwedSize, _bounds.OwedPosition);
        if (size is { } s && _windowMode == WindowMode.Windowed) SetNativeWindowSize(s.X, s.Y);
        if (position is { } p && _windowMode == WindowMode.Windowed) SetNativeWindowPosition(p.X, p.Y);
        // Windows rescales a window that moves to a display of another scale.
        if (position.HasValue && size is { } kept && kept != NativeSize && _windowMode == WindowMode.Windowed)
            SetNativeWindowSize(kept.X, kept.Y);
    }

    // CurrentDisplay gives a maximized or minimized window's own bounds, which are not the windowed ones.
    bool NativeShowsOwnBounds => _windowMode == WindowMode.Windowed && !_waiting.Any && !_bounds.Owes &&
        (NativeWindowMaximized || NativeWindowMinimized);

    void ApplyNativeDisplay(DisplaySettings settings)
    {
        var read = WindowedDisplayBounds();
        _nativeMetrics = ReadNativeMetrics();
        var displays = EnumerateNativeMonitors().Select(monitor => (monitor.X, monitor.Y, monitor.Width, monitor.Height));
        var asked = SnapshotBounds.Asked(settings, _windowMode, NativeFullscreenBounds(), [.. displays]);
        // A part left as CurrentDisplay gave it asks for nothing.
        bool resizes = asked.Size && (settings.Width, settings.Height) != (read.Width, read.Height);
        bool moves = asked.Position && (settings.X, settings.Y) != (read.X, read.Y);
        // One changed bound restores a maximized window, which then takes both.
        if (NativeShowsOwnBounds && (resizes || moves)) (resizes, moves) = asked;
        bool changesMode = settings.WindowMode != WindowMode || _nativeOutstandingFullscreen.HasValue;
        var display = NativeSnapshotDisplay(settings, asksPlace: (settings.X, settings.Y) != (read.X, read.Y));
        if (changesMode) ApplyNativeMode(settings.WindowMode, display);
        // The mode already waits, so only its display changes.
        else if (display is { } waits) _waiting.Display = new(waits, Centres: false);

        Vector2D<int>? size = resizes ? new(settings.Width, settings.Height) : null;
        var position = PlaceFrom(settings, asked, moves);
        // The bounds belong to the same request as the mode.
        if (!changesMode && (size.HasValue || position.HasValue)) _planAnswer.Stop();
        TakeNativeBounds(size, position);
    }

    /// <summary>The display a snapshot takes the window to before it goes fullscreen, or null when it stays.</summary>
    uint? NativeSnapshotDisplay(DisplaySettings settings, bool asksPlace)
    {
        // Against a display that waits, a place given back as it was read counts as none. Only a launch monitor takes over.
        if (!asksPlace && _waiting.Display.HasValue)
            settings = settings with { X = DisplaySettings.PositionUnspecified, Y = DisplaySettings.PositionUnspecified };
        var displays = ReadNativeMonitors();
        int index = FullscreenMonitorFor(settings, displays.ConvertAll(entry => entry.Monitor));
        if (index < 0) return null;
        uint id = displays[index].Display;
        // What already waits for that display keeps its centre.
        if (_waiting.Display is { } waiting) return waiting.Id == id ? null : id;
        // The window's own display is named only when a waiting position would take fullscreen elsewhere.
        bool positionWaits = NativeRequestWaits && _bounds.OwedPosition is not null;
        return id == _nativeMetrics.display_id && !positionWaits ? null : id;
    }

    void GoToNativeDisplay(uint display, WindowMode mode)
    {
        // Borderless covers a display from anywhere, and an exclusive window has to be on it first.
        if (mode == WindowMode.BorderlessFullscreen) _coverDisplay = display;
        else if (FindNativeMonitor(display) is { } monitor) TryNative(() => PlaceNativeOnMonitor(new(display, Centres: false), monitor));
    }

    // On a MacBook with a notch SDL reports a fullscreen window below its display's origin.
    List<(int X, int Y, int Width, int Height)> NativeFullscreenBounds()
    {
        List<(int X, int Y, int Width, int Height)> covered = [CurrentMonitorBounds()];
        var bounds = ReadNativeMetrics().bounds;
        if (_windowMode != WindowMode.Windowed) covered.Add((bounds.x, bounds.y, bounds.width, bounds.height));
        return covered;
    }

    void MoveNativeToMonitor(int index, bool opens = false)
    {
        var monitors = ReadNativeMonitors();
        if (index < 0 || index >= monitors.Count) return;
        _planAnswer.Stop();
        RefreshNativeFullscreen();
        if (NativeRequestWaits)
        {
            _waiting.Display = new(monitors[index].Display, Centres: true);
            EndNativeWait(NativeRequest.Display);
        }
        else PlaceNativeOnMonitor(new(monitors[index].Display, Centres: true), monitors[index].Monitor, opens);
    }

    void PlaceNativeOnMonitor(TargetDisplay target, MonitorInfo monitor, bool opens = false)
    {
        var (display, centres) = target;
        // An exclusive window cannot move, so the monitor is kept for the borderless that follows its exit.
        if (NativeExitAwaitsBorderless) _coverDisplay = display;
        if (_windowMode == WindowMode.BorderlessFullscreen || (_windowMode == WindowMode.Windowed && NativeWindowCanMove))
            RestoreMaximizedNativeWindow();
        var size = _bounds.Size;
        var (x, y) = opens
            ? OpeningPlace(ReadNativeDisplay(display), size)
            : WindowPlacement.CenterOn(monitor, size.X, size.Y);
        if (centres && NativeWindowCanMove) _bounds.Ask(null, new(x, y));
        if (_windowMode == WindowMode.BorderlessFullscreen)
            RealizeNativeMode(WindowMode.BorderlessFullscreen, (monitor.X, monitor.Y, monitor.Width, monitor.Height));
        else if (_windowMode == WindowMode.Windowed && centres) SendNativeBounds();
        else if (_windowMode == WindowMode.Windowed)
        {
            // Only fullscreen follows, and its exit goes to the windowed place and not to this centre.
            _bounds.LeavePlace();
            SetNativeWindowPosition(x, y);
        }
    }

    void RealizeNativeMode(WindowMode mode, (int X, int Y, int W, int H) monitor)
    {
        bool windowed = mode == WindowMode.Windowed;
        ApplyNativePlan(() =>
        {
            ulong interval = _nativeFullscreenInterval;
            // AppKit counts a window as zoomed when it gets its frame back while it fills the display, and SDL drops the
            // bounds of a zoomed window.
            if (windowed && WindowHandleKind == GpuWindowKind.Cocoa)
            {
                KeepOwedBoundsVisible();
                SetOwedBounds();
            }
            if (interval != _nativeFullscreenInterval) return;
            SetNativeWindowBorder(windowed);
            if (interval != _nativeFullscreenInterval) return;
            if (windowed) SendNativeBounds();
            else CoverNativeDisplay(ComputeWindowModePlan(mode, monitor));
        }, () => windowed ? HasWindowedBounds
            : (NativeSize, NativePosition) == (new Vector2D<int>(monitor.W, monitor.H), new Vector2D<int>(monitor.X, monitor.Y)));
    }

    bool HasWindowedBounds => !_bounds.Owes && !_bounds.Answers;

    /// <summary>Applies a plan, and notes what the window showed before it if the window gives no answer.</summary>
    void ApplyNativePlan(Action plan, Func<bool> arrived)
    {
        var before = (NativeSize, NativePosition);
        bool restored = !NativeWindowMaximized;
        _planAnswer.Stop();
        plan();
        if (WindowHandleKind != GpuWindowKind.X11 || !restored || before != (NativeSize, NativePosition) || arrived()) return;
        _shownBeforePlan = before;
        _planAnswer.Start(WindowClock());
    }

    void CoverNativeDisplay(WindowModePlan plan)
    {
        ulong interval = _nativeFullscreenInterval;
        // Windows rescales a window that moves to a display of another scale, so it grows on the one it covers.
        // The move after the size stays, because an X11 panel can hold the smaller window off the origin.
        if (plan.SetPosition) SetNativeWindowPosition(plan.X, plan.Y);
        if (interval == _nativeFullscreenInterval) SetNativeWindowSize(plan.Width, plan.Height);
        if (plan.SetPosition && interval == _nativeFullscreenInterval) SetNativeWindowPosition(plan.X, plan.Y);
    }

    void SettleNativeWindow()
    {
        long now = WindowClock();
        _bounds.Turn(now);
        _planAnswer.Turn(now);
        ObserveNativeFullscreen();
        if (NativeWindowMinimized) _waiting.RestoreAsked = false;
        // Only the poll applies what waits. A refresh can run inside a fullscreen edge that has not settled yet.
        if (_nativeClosed || NativeWindowMinimized) return;
        RepeatUnansweredPlan();
        if (!NativeRequestWaits || !IsRestoredForPlan()) return;
        var waiting = _waiting;
        _waiting = default;
        ApplyNativeWaiting(waiting);
        if (waiting.Repeats) _planAnswer.Stop();
    }

    // X11 can report a window as maximized a turn after its return, and its window manager drops what it was asked for in between.
    void RepeatUnansweredPlan()
    {
        if (!_planAnswer.Runs) return;
        if (NativeWindowMaximized)
        {
            (_waiting.Mode, _waiting.Repeats) = (WindowMode, true);
            _bounds.OweUnanswered(putBack: _systemPutsBack && WindowMode == WindowMode.Windowed);
        }
        else if (_shownBeforePlan == (NativeSize, NativePosition)) return;
        _planAnswer.Stop();
    }

    bool IsRestoredForPlan()
    {
        // Exclusive fullscreen takes a maximized window as it is.
        if (!NativeWindowMaximized || _waiting.Mode == WindowMode.ExclusiveFullscreen) return true;
        // Only the compositor moves a Wayland window, so a display alone is no reason to restore one.
        if (!(_waiting.Mode.HasValue || _bounds.Owes || NativeWindowCanMove)) return true;
        // An X11 window manager can take longer than SDL waits for it. The window tells when it is done.
        if (_waiting.RestoreAsked) return false;
        _waiting.RestoreAsked = true;
        try { RestoreMaximizedNativeWindow(); }
        catch (NativeWindowException) { return true; }
        return !NativeWindowMaximized;
    }

    /// <summary>Applies what waits for a restored window, because somebody has asked for something else since.</summary>
    void EndNativeWait(NativeRequest asked)
    {
        if (!_waiting.RestoreAsked || NativeWindowMinimized) return;
        var waiting = _waiting;
        _waiting = default;
        ApplyNativeWaiting(waiting, asked);
    }

    void ApplyNativeWaiting(WaitingPlan waiting, NativeRequest asked = NativeRequest.None)
    {
        NativeWindowException? refusal = null;
        var mode = waiting.Mode;
        MonitorInfo? monitor = null;
        var target = waiting.Display.GetValueOrDefault();
        if (waiting.Display.HasValue) TryNative(() => monitor = FindNativeMonitor(target.Id));
        // An exclusive window cannot move, so it goes to its display before the entry.
        if (mode == WindowMode.ExclusiveFullscreen && monitor is { } first)
            Take(NativeRequest.Display, () => PlaceNativeOnMonitor(target, first));
        if (mode is { } wanted) Take(NativeRequest.Mode, () => ChangeNativeMode(wanted));
        else if (_windowMode == WindowMode.Windowed && _bounds.Owes)
            Take(NativeRequest.Bounds, () =>
            {
                if (asked != NativeRequest.None) RestoreMaximizedNativeWindow();
                ApplyNativePlan(SendNativeBounds, () => HasWindowedBounds);
            });
        if (mode != WindowMode.ExclusiveFullscreen && monitor is { } last &&
            (target.Centres || _windowMode == WindowMode.BorderlessFullscreen || NativeExitAwaitsBorderless))
            Take(NativeRequest.Display, () => PlaceNativeOnMonitor(target, last));
        if (refusal is not null) ExceptionDispatchInfo.Throw(refusal);

        // Whoever asked for what waited has gone on, and a refusal thrown from the poll would end the game's loop.
        void Take(NativeRequest request, Action step)
        {
            try { step(); }
            catch (NativeWindowException failure) { if (request == asked) refusal = failure; }
        }
    }

    static void TryNative(Action step)
    {
        try { step(); }
        catch (NativeWindowException) { }
    }

    /// <summary>The bounds of windowed mode, or the window's own while it is maximized or minimized and nothing waits.</summary>
    (int X, int Y, int Width, int Height) NativeWindowedBounds()
    {
        _nativeMetrics = ReadNativeMetrics();
        FollowNativeWindow();
        var own = _nativeMetrics.bounds;
        if (NativeShowsOwnBounds) return (own.x, own.y, own.width, own.height);
        var (size, position) = (_bounds.Size, _bounds.Position);
        if (!NativeWindowCanMove) return (own.x, own.y, size.X, size.Y);
        if (_waiting.Display is not { Centres: true } target || FindNativeMonitor(target.Id) is not { } monitor)
            return (position.X, position.Y, size.X, size.Y);
        var (x, y) = WindowPlacement.CenterOn(monitor, size.X, size.Y);
        return (x, y, size.X, size.Y);
    }

    void WaitForNativeMode(WindowMode mode)
    {
        // Fullscreen covers the display that holds a position asked for before it.
        if (mode != WindowMode.Windowed && WindowMode == WindowMode.Windowed && _windowMode == WindowMode.Windowed &&
            _waiting.Display is null && _bounds.OwedPosition is { } place)
        {
            var displays = ReadNativeMonitors();
            int index = WindowPlacement.MonitorIndexFor(place.X, place.Y, _bounds.Size.X, _bounds.Size.Y,
                displays.ConvertAll(entry => entry.Monitor));
            if (index >= 0) _waiting.Display = new(displays[index].Display, Centres: false);
        }
        _waiting.Mode = mode;
    }
}
