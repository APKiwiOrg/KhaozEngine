using KhaozEngine.Gpu;
using static KhaozEngine.Native.Interop.khaoz_platform_window_flag;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    // Set when a window left fullscreen by itself. It can be maximized then, and only a restore shows its own bounds.
    bool _nativeFollowsSize;
    bool _nativeFollowsPosition;

    bool NativeWindowMinimized => HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_MINIMIZED);
    bool NativeWindowCanMove => _nativeWindowKind != GpuWindowKind.Wayland;

    void MoveNativeToMonitor(MonitorInfo monitor)
    {
        if (_windowMode == WindowMode.Windowed && NativeWindowCanMove) RestoreMaximizedNativeWindow();
        var (x, y) = WindowPlacement.CenterOn(monitor, WindowWidth, WindowHeight);
        if (_windowMode != WindowMode.BorderlessFullscreen)
        {
            MoveTo(x, y);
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
}
