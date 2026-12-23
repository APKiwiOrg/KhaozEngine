using System;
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
        _owed.Ask(size, position, leavesFullscreen ? OwedSource.FullscreenExit : waits ? OwedSource.Return : OwedSource.None,
            keepsMonitor: !windowed);
        if (!windowed || waits) return;

        // Bounds the window already has ask for nothing, so they leave a maximized window as it is.
        var bounds = _nativeMetrics.bounds;
        if ((size is { } s && s != new Vector2D<int>(bounds.width, bounds.height)) ||
            (NativeWindowCanMove && position is { } p && p != new Vector2D<int>(bounds.x, bounds.y)))
            RestoreMaximizedNativeWindow();
        if (_windowMode == WindowMode.Windowed && size is { } wantedSize)
        {
            SetWindowSize(wantedSize.X, wantedSize.Y, rememberIfInterrupted: true);
            size = null;
        }
        if (_windowMode == WindowMode.Windowed && position is { } wantedPosition)
        {
            SetWindowPosition(wantedPosition.X, wantedPosition.Y, rememberIfInterrupted: true);
            position = null;
        }
        if (_windowMode == WindowMode.ExclusiveFullscreen)
            _owed.Ask(size, position, OwedSource.FullscreenExit, keepsMonitor: false);
    }

    void ApplyNativeDisplayBounds(in DisplaySettings settings)
    {
        Vector2D<int>? size = settings.Width > 0 && settings.Height > 0 ? new(settings.Width, settings.Height) : null;
        Vector2D<int>? position = null;
        if (settings.HasPosition)
        {
            var (x, y) = WindowPlacement.ClampVisible(settings.X, settings.Y,
                size?.X ?? WindowWidth, size?.Y ?? WindowHeight, Monitors);
            position = new(x, y);
        }
        RequestNativeBounds(size, position);
    }

    void MoveNativeToMonitor(int index)
    {
        var monitors = ReadNativeMonitors();
        if (index < 0 || index >= monitors.Count) return;
        RefreshNativeFullscreen();
        if (NativeRequestWaits) _owed.AskMonitor(monitors[index].Display);
        else PlaceNativeOnMonitor(monitors[index].Monitor, centres: true);
    }

    void PlaceNativeOnMonitor(MonitorInfo monitor, bool centres)
    {
        if (_windowMode == WindowMode.Windowed && NativeWindowCanMove) RestoreMaximizedNativeWindow();
        var (x, y) = WindowPlacement.CenterOn(monitor, WindowWidth, WindowHeight);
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
        var bounds = _nativeMetrics.bounds;
        _owed.ReadWindow(new(bounds.width, bounds.height), new(bounds.x, bounds.y));
        RealizeNativePlan(ComputeWindowModePlan(mode, monitor));
    }

    void SettleNativeWindow()
    {
        ObserveNativeFullscreen();
        // Only the poll applies what waits. A refresh can run inside a fullscreen edge that has not settled yet.
        if (_owed.Waits && !_nativeClosed && !NativeWindowMinimized) ApplyNativeWaiting(_owed.TakeWaiting());
    }

    void ApplyNativeWaiting(WaitingRequest waiting)
    {
        var mode = waiting.Mode;
        MonitorInfo? monitor = waiting.Monitor is { } owed ? FindNativeMonitor(owed.Display) : null;
        bool centres = waiting.Monitor is { Centres: true };
        // The bounds and the monitor pick the display that exclusive fullscreen takes. The other modes set them again.
        if (mode is null or WindowMode.ExclusiveFullscreen) TryNative(() => RequestNativeBounds(waiting.Size, waiting.Position));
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
}
