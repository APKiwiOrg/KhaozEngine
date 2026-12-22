using KhaozEngine.Native.Interop;
using Silk.NET.Windowing;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_platform_window_flag;

namespace KhaozEngine.Windowing;

internal enum HostWindowState { Normal, Minimized, Maximized, Fullscreen }

public sealed partial class AppWindow
{
    WindowBorderTarget _nativeBorder = WindowBorderTarget.Resizable;

    /// <summary>The window's own state and border. SDL reports no border off Win32, so there it is the one last set.</summary>
    internal (HostWindowState State, WindowBorderTarget Border) HostState =>
        UsesNativeWindow ? ReadNativeHostState() : ReadSilkHostState();

    /// <summary>The monitor the host attached the window to, or null when it names none, as Silk does outside fullscreen.</summary>
    internal (int X, int Y, int Width, int Height)? AttachedMonitorBounds =>
        UsesNativeWindow || SilkWindow.Monitor is not null ? CurrentMonitorBounds() : null;

    (HostWindowState, WindowBorderTarget) ReadSilkHostState() =>
        (SilkWindow.WindowState switch
        {
            WindowState.Minimized => HostWindowState.Minimized,
            WindowState.Maximized => HostWindowState.Maximized,
            WindowState.Fullscreen => HostWindowState.Fullscreen,
            _ => HostWindowState.Normal,
        }, SilkWindow.WindowBorder == WindowBorder.Hidden ? WindowBorderTarget.Hidden : WindowBorderTarget.Resizable);

    unsafe (HostWindowState, WindowBorderTarget) ReadNativeHostState()
    {
        var metrics = ReadNativeMetrics();
        khaoz_platform_native_handles handles;
        int status = khaoz_platform_window_native_handles(NativeWindow, &handles);
        // A driver without handles has no frame to read. Any other failure would look like a window that is never maximized.
        if (handles.result.reason != (uint)khaoz_platform_reason.KHAOZ_PLATFORM_REASON_NO_NATIVE_HANDLES)
            CheckNative(status, handles.result, "read window handles");
        // The platform ABI has no maximized flag and no border, so a Win32 window is asked directly.
        WindowsWindowFrame? frame = handles.kind == (uint)khaoz_platform_window_kind.KHAOZ_PLATFORM_WINDOW_KIND_WIN32
            ? WindowsWindowFrame.Read((nint)handles.window) : null;
        var state = HasNativeFlag(metrics, KHAOZ_PLATFORM_WINDOW_MINIMIZED) ? HostWindowState.Minimized
            : HasNativeFlag(metrics, KHAOZ_PLATFORM_WINDOW_FULLSCREEN) ? HostWindowState.Fullscreen
            : frame is { Maximized: true } ? HostWindowState.Maximized : HostWindowState.Normal;
        var border = frame is { } shown ? shown.Border
            : state == HostWindowState.Fullscreen ? WindowBorderTarget.Hidden : _nativeBorder;
        return (state, border);
    }
}
