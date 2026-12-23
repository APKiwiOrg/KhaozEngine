using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using Silk.NET.Maths;
using static KhaozEngine.Native.Interop.khaoz_platform_window_flag;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    readonly OwedPlacement _owed = new();

    bool NativeWindowMinimized => HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_MINIMIZED);
    bool NativeWindowCanMove => _nativeWindowKind != GpuWindowKind.Wayland;
    // A request made between the return and the next poll joins what waits, so the later one still wins.
    bool NativeRequestWaits => NativeWindowMinimized || _owed.Waits;

    void RequestNativeBounds(Vector2D<int>? size, Vector2D<int>? position)
    {
        RefreshNativeFullscreen();
        bool windowed = WindowMode == WindowMode.Windowed;
        bool waits = windowed && NativeRequestWaits;
        bool leavesFullscreen = _windowMode == WindowMode.ExclusiveFullscreen || WindowMode == WindowMode.ExclusiveFullscreen;
        // Bounds the window already has leave a maximized window as it is, and nothing here tells it from a normal one.
        bool own = _windowMode == WindowMode.Windowed && !_owed.Waits && HasNativeBounds(size, position);
        if (own) _owed.AskOwnBounds(size, position);
        else _owed.Ask(size, position,
            leavesFullscreen ? OwedSource.FullscreenExit : waits ? OwedSource.Return : OwedSource.None, keepsMonitor: !windowed);
        if (!windowed || waits) return;
        // Sent now, these bounds would keep a window at the display's size that the system is about to put back.
        if (own && _owed.IsLeavingFullscreen(NativeSize, NativePosition)) return;

        if (!own) RestoreMaximizedNativeWindow();
        if (_windowMode == WindowMode.Windowed && size is { } wantedSize)
        {
            SetWindowSize(wantedSize.X, wantedSize.Y, rememberIfInterrupted: !own);
            size = null;
        }
        if (_windowMode == WindowMode.Windowed && position is { } wantedPosition)
        {
            SetWindowPosition(wantedPosition.X, wantedPosition.Y, rememberIfInterrupted: !own);
            position = null;
        }
        if (_windowMode == WindowMode.ExclusiveFullscreen && !own)
            _owed.Ask(size, position, OwedSource.FullscreenExit, keepsMonitor: false);
    }

    Vector2D<int> NativeSize => new(_nativeMetrics.bounds.width, _nativeMetrics.bounds.height);
    Vector2D<int> NativePosition => new(_nativeMetrics.bounds.x, _nativeMetrics.bounds.y);

    bool HasNativeBounds(Vector2D<int>? size, Vector2D<int>? position) =>
        (size is not { } s || s == NativeSize) && (position is not { } p || !NativeWindowCanMove || p == NativePosition);

    void ApplyNativeDisplay(DisplaySettings settings)
    {
        var read = CurrentDisplay;
        var displays = EnumerateNativeMonitors().Select(monitor => (monitor.X, monitor.Y, monitor.Width, monitor.Height));
        var asked = SnapshotBounds.Asked(settings, _windowMode, NativeFullscreenBounds(), [.. displays]);
        bool sameSize = (settings.Width, settings.Height) == (read.Width, read.Height);
        bool samePosition = (settings.X, settings.Y) == (read.X, read.Y);
        // While a request waits, a part left as CurrentDisplay gave it asks for nothing.
        bool asksSize = asked.Size && !(sameSize && _owed.Waits);
        bool asksPosition = asked.Position && !(samePosition && _owed.Waits) && !IsKeptOwnPosition(settings);
        // The window's own bounds are asked for first, because a new mode changes them.
        bool own = _windowMode == WindowMode.Windowed && (sameSize || !asksSize) && (samePosition || !asksPosition);
        if (own) AskBounds();
        if (settings.WindowMode != WindowMode || _nativeOutstandingFullscreen.HasValue) ApplyNativeMode(settings.WindowMode);
        if (!own) AskBounds();

        void AskBounds()
        {
            if (!asksSize && !asksPosition) return;
            Vector2D<int>? size = asksSize ? new(settings.Width, settings.Height) : null;
            Vector2D<int>? position = null;
            if (asksPosition)
            {
                var shown = CurrentDisplay;
                var placed = size ?? (shown.WindowMode == WindowMode.Windowed ? new(shown.Width, shown.Height) : _owed.Size);
                var (x, y) = WindowPlacement.ClampVisible(settings.X, settings.Y, placed.X, placed.Y, Monitors);
                position = new(x, y);
            }
            RequestNativeBounds(size, position);
        }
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
        RefreshNativeFullscreen();
        if (NativeRequestWaits) _owed.AskMonitor(monitors[index].Display);
        else PlaceNativeOnMonitor(monitors[index].Monitor, centres: true, opens ? monitors[index].Display : null);
    }

    void PlaceNativeOnMonitor(MonitorInfo monitor, bool centres, uint? opensOn = null)
    {
        if (_windowMode == WindowMode.Windowed && NativeWindowCanMove) RestoreMaximizedNativeWindow();
        var size = WindowedSize;
        var (x, y) = opensOn is { } display
            ? OpeningPlace(ReadNativeDisplay(display), size)
            : WindowPlacement.CenterOn(monitor, size.X, size.Y);
        if (_windowMode == WindowMode.BorderlessFullscreen)
        {
            RealizeNativeMode(WindowMode.BorderlessFullscreen, (monitor.X, monitor.Y, monitor.Width, monitor.Height));
            if (centres) _owed.Ask(null, new(x, y), OwedSource.None, keepsMonitor: false);
        }
        else if (centres) RequestNativeBounds(null, new(x, y));
        else if (_windowMode == WindowMode.Windowed) SetWindowPosition(x, y);
    }

    void RealizeNativeMode(WindowMode mode, (int X, int Y, int W, int H) monitor)
    {
        ulong interval = _nativeFullscreenInterval;
        RestoreMaximizedNativeWindow();
        if (interval != _nativeFullscreenInterval) return;
        _owed.ReadWindow(NativeSize, NativePosition);
        // Borderless replaces bounds that are still unknown. Windowed mode leaves them to the system, which puts the window back.
        if (mode != WindowMode.Windowed)
        {
            _owed.KeepOwnPosition(NativeSize, NativePosition);
            _owed.CoverDisplay();
            _owed.ForgetWindow();
        }
        var plan = ComputeWindowModePlan(mode, monitor);
        RealizeNativePlan(plan with
        {
            SetSize = plan.SetSize && _owed.SizeFrom != OwedSource.Window,
            SetPosition = plan.SetPosition && _owed.PositionFrom != OwedSource.Window,
        });
    }

    // SDL's X11 exit can end while the window still has the display's bounds, so its own are read before the entry.
    void ReadNativeBoundsBeforeEntry()
    {
        RestoreMaximizedNativeWindow();
        if (_windowMode == WindowMode.Windowed) _owed.ReadWindow(NativeSize, NativePosition);
    }

    void SettleNativeWindow()
    {
        ObserveNativeFullscreen();
        // Only the poll applies what waits. A refresh can run inside a fullscreen edge that has not settled yet.
        if (!_owed.Waits || _nativeClosed || NativeWindowMinimized) return;
        ApplyNativeWaiting(_owed.TakeWaiting());
        _owed.FinishWaiting();
        SettleNativeExit();
    }

    void SettleNativeExit()
    {
        if (_windowMode == WindowMode.Windowed) _owed.SettleExit(NativeSize, NativePosition);
    }

    void ApplyNativeWaiting(WaitingRequest waiting)
    {
        var mode = waiting.Mode;
        MonitorInfo? monitor = null;
        if (waiting.Monitor is { } owed) TryNative(() => monitor = FindNativeMonitor(owed.Display));
        bool centres = waiting.Monitor is { Centres: true };
        // Fullscreen covers the display the window is on, and an exclusive window cannot move. Windowed mode sets its own bounds.
        if (mode != WindowMode.Windowed) TryNative(() => RequestNativeBounds(waiting.Size, waiting.Position));
        if (mode == WindowMode.ExclusiveFullscreen && monitor is { } first) TryNative(() => PlaceNativeOnMonitor(first, centres));
        if (mode is { } wanted) TryNative(() => ApplyNativeMode(wanted));
        if (mode != WindowMode.ExclusiveFullscreen && monitor is { } last &&
            (centres || _windowMode == WindowMode.BorderlessFullscreen))
            TryNative(() => PlaceNativeOnMonitor(last, centres));
    }

    // Whoever asked has gone on, and a refusal thrown from the poll would end the game's loop.
    static void TryNative(Action step)
    {
        try { step(); }
        catch (NativeWindowException) { }
    }

    /// <summary>The window's bounds, or the ones it takes on its return while a request waits.</summary>
    (int X, int Y, int Width, int Height) NativeDisplayBounds()
    {
        var bounds = ReadNativeMetrics().bounds;
        var own = (X: bounds.x, Y: bounds.y, Width: bounds.width, Height: bounds.height);
        var mode = WindowMode;
        if (!_owed.Waits || (mode == WindowMode.ExclusiveFullscreen && _windowMode == mode)) return own;

        var placed = own;
        if (Takes(_owed.SizeFrom)) (placed.Width, placed.Height) = (_owed.Size.X, _owed.Size.Y);
        if (NativeWindowCanMove && Takes(_owed.PositionFrom) && _owed.WindowedPosition(CurrentMonitorBounds()) is { } position)
            (placed.X, placed.Y) = (position.X, position.Y);
        MonitorInfo? monitor = _owed.Monitor is { } owed ? FindNativeMonitor(owed.Display) : null;
        if (mode == WindowMode.Windowed)
        {
            if (NativeWindowCanMove && monitor is { } target && _owed.Monitor is { Centres: true })
                (placed.X, placed.Y) = WindowPlacement.CenterOn(target, placed.Width, placed.Height);
            return placed;
        }

        var covered = own;
        // A borderless window takes a monitor's size even where only the compositor can move it.
        if (monitor is { } m && (NativeWindowCanMove || mode == WindowMode.BorderlessFullscreen))
            covered = (m.X, m.Y, m.Width, m.Height);
        else if (_owed.Mode.HasValue) covered = DisplayHolding(placed);
        if (covered.Width <= 0 || covered.Height <= 0) return own;
        return NativeWindowCanMove ? covered : own with { Width = covered.Width, Height = covered.Height };

        // Windowed mode sets every bound it knows, and leaves the ones that come from the window.
        bool Takes(OwedSource from) => from == OwedSource.Return ||
            (mode == WindowMode.Windowed && _owed.Mode.HasValue && from != OwedSource.Window);
    }

    (int X, int Y, int Width, int Height) DisplayHolding((int X, int Y, int Width, int Height) placed)
    {
        if (_owed.PositionFrom != OwedSource.Return || _windowMode != WindowMode.Windowed || !NativeWindowCanMove)
            return CurrentMonitorBounds();
        var monitors = Monitors;
        int index = WindowPlacement.MonitorIndexFor(placed.X, placed.Y, placed.Width, placed.Height, monitors);
        return index < 0 ? default : (monitors[index].X, monitors[index].Y, monitors[index].Width, monitors[index].Height);
    }
}
