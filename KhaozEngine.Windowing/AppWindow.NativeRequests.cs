using KhaozEngine.Gpu;
using Silk.NET.Maths;
using static KhaozEngine.Native.Interop.khaoz_platform_window_flag;

namespace KhaozEngine.Windowing;

/// <summary>What a minimized window was asked for and takes when it returns.</summary>
internal readonly record struct NativeWaitingRequest(WindowMode? Mode, MonitorInfo? Monitor, bool Size, bool Position);

public sealed partial class AppWindow
{
    NativeWaitingRequest? _nativeWaiting;

    // Set when a window left fullscreen by itself. It can be maximized then, and only a restore shows its own bounds.
    bool _nativeFollowsSize;
    bool _nativeFollowsPosition;

    bool NativeWindowMinimized => HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_MINIMIZED);
    bool NativeWindowCanMove => _nativeWindowKind != GpuWindowKind.Wayland;

    void RequestNativeBounds(Vector2D<int>? size, Vector2D<int>? position)
    {
        RefreshNativeFullscreen();
        if (size is { } newSize) (_windowedSize, _nativeFollowsSize) = (newSize, false);
        if (position is { } newPosition) (_windowedPos, _nativeFollowsPosition) = (newPosition, false);
        if (_windowMode == WindowMode.ExclusiveFullscreen || WindowMode == WindowMode.ExclusiveFullscreen)
            KeepNativeBoundsForExit(size, position);
        if (WindowMode != WindowMode.Windowed) return;
        if (NativeWindowMinimized)
        {
            var waiting = _nativeWaiting.GetValueOrDefault();
            _nativeWaiting = waiting with
            {
                Monitor = position.HasValue ? null : waiting.Monitor,
                Size = waiting.Size || size.HasValue,
                Position = waiting.Position || position.HasValue,
            };
            return;
        }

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
        if (_windowMode == WindowMode.ExclusiveFullscreen) KeepNativeBoundsForExit(size, position);
    }

    void KeepNativeBoundsForExit(Vector2D<int>? size, Vector2D<int>? position)
    {
        _nativeRestoreSizeOnExit |= size.HasValue;
        _nativeRestorePositionOnExit |= position.HasValue;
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

    void MoveNativeToMonitor(MonitorInfo monitor)
    {
        RefreshNativeFullscreen();
        if (NativeWindowMinimized)
        {
            _nativeWaiting = _nativeWaiting.GetValueOrDefault() with { Monitor = monitor, Position = false };
            return;
        }
        if (_windowMode == WindowMode.Windowed && NativeWindowCanMove) RestoreMaximizedNativeWindow();
        var (x, y) = WindowPlacement.CenterOn(monitor, WindowWidth, WindowHeight);
        if (_windowMode != WindowMode.BorderlessFullscreen)
        {
            RequestNativeBounds(null, new(x, y));
            return;
        }
        RealizeNativeMode(WindowMode.BorderlessFullscreen, (monitor.X, monitor.Y, monitor.Width, monitor.Height));
        (_windowedPos, _nativeFollowsPosition) = (new(x, y), false);
    }

    void RealizeNativeMode(WindowMode mode, (int X, int Y, int W, int H) monitor)
    {
        ulong interval = _nativeFullscreenInterval;
        RestoreMaximizedNativeWindow();
        if (interval != _nativeFullscreenInterval) return;
        var bounds = _nativeMetrics.bounds;
        if (_nativeFollowsSize && bounds.width > 0 && bounds.height > 0) _windowedSize = new(bounds.width, bounds.height);
        if (_nativeFollowsPosition) _windowedPos = new(bounds.x, bounds.y);
        _nativeFollowsSize = _nativeFollowsPosition = false;
        RealizeNativePlan(ComputeWindowModePlan(mode, monitor));
    }

    void ApplyNativeWaiting()
    {
        if (_nativeWaiting is not { } waiting) return;
        _nativeWaiting = null;
        // The bounds and the monitor pick the display that exclusive fullscreen takes. The other modes set them again.
        if (waiting.Mode is null or WindowMode.ExclusiveFullscreen)
        {
            RequestNativeBounds(waiting.Size ? _windowedSize : null, waiting.Position ? _windowedPos : null);
            if (waiting.Monitor is { } display) MoveNativeToMonitor(display);
        }
        if (waiting.Mode is not { } mode) return;
        // Whoever asked has gone on, and WindowMode reports the mode the window kept.
        try { ApplyNativeMode(mode); }
        catch (NativeWindowException) when (mode == WindowMode.ExclusiveFullscreen) { return; }
        if (mode != WindowMode.ExclusiveFullscreen && waiting.Monitor is { } monitor) MoveNativeToMonitor(monitor);
    }
}
