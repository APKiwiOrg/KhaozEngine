using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using Silk.NET.Maths;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_platform_reason;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    [ThreadStatic] static List<AppWindow>? s_nativeWindows;
    [ThreadStatic] static bool s_nativeRunActive;

    readonly nint _nativeWindow;
    bool _nativeClosed;
    GpuWindowKind _nativeWindowKind;

    // A publish without the Silk host folds both to true, so every Silk branch behind them is dropped.
    bool UsesNativeWindow => !SilkWindowHost.IsSupported || _nativeWindow != 0;
    static bool IsNative(WindowHost? host) => !SilkWindowHost.IsSupported || host == WindowHost.Sdl;
    unsafe khaoz_platform_window* NativeWindow => (khaoz_platform_window*)_nativeWindow;

    static unsafe nint CreateNativeWindow(string title, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        try
        {
            NativePlatformApi.Require();
            byte[] utf8 = Encoding.UTF8.GetBytes(title + '\0');
            fixed (byte* bytes = utf8)
            {
                khaoz_platform_window_settings settings = new()
                {
                    size = (uint)sizeof(khaoz_platform_window_settings),
                    version = KHAOZ_PLATFORM_RECORD_VERSION,
                    title = (sbyte*)bytes,
                    width = width,
                    height = height,
                };
                khaoz_platform_window* window = null;
                khaoz_platform_result result;
                CheckNative(khaoz_platform_window_create(&settings, &window, &result), result, "create window");
                return (nint)window;
            }
        }
        catch (NativeLibraryUnavailableException error)
        {
            throw NativeWindowBackend.Unavailable(error);
        }
    }

    void RegisterNativeWindow((float Fraction, float MaxScale)? fit)
    {
        (s_nativeWindows ??= new List<AppWindow>()).Add(this);
        var metrics = _nativeMetrics = ReadNativeMetrics();
        _accumulator.OnFocusChanged(HasNativeFlag(metrics, khaoz_platform_window_flag.KHAOZ_PLATFORM_WINDOW_FOCUSED));
        _accumulator.EnableTextInput();
        _accumulator.EnablePointerGestures();
        ReadNativeGestureFailure();

        var display = ReadNativeDisplay(0);
        if (fit is { } sizing)
        {
            var screen = new ScreenMetrics(display.usable_bounds.width, display.usable_bounds.height,
                display.coordinates_per_point);
            var (width, height) = FitScaledSize(screen, _owed.Size.X, _owed.Size.Y,
                sizing.Fraction, sizing.MaxScale);
            if (width != _owed.Size.X || height != _owed.Size.Y) Resize(width, height);
        }

        // SDL's own centre leaves no room for the title bar. Nobody asked for this place, so _owed does not learn it
        // and a driver that cannot move a window, such as SDL's offscreen one, still opens it.
        if (!NativeWindowCanMove) return;
        var (x, y) = OpeningPlace(display, WindowedSize);
        TryNative(() => SetWindowPosition(x, y));
    }

    static (int X, int Y) OpeningPlace(in khaoz_platform_display display, Vector2D<int> size)
    {
        var area = display.usable_bounds;
        return WindowPlacement.OpenIn(new(0, "", area.x, area.y, area.width, area.height), size.X, size.Y,
            display.coordinates_per_point);
    }

    void BeginNativeDisposal()
    {
        _nativeClosed = true;
        s_nativeWindows?.Remove(this);
    }

    unsafe void DestroyNativeWindow()
    {
        khaoz_platform_result result;
        CheckNative(khaoz_platform_window_destroy(NativeWindow, &result), result, "destroy window");
    }

    unsafe void HideNativeWindow()
    {
        khaoz_platform_result result;
        khaoz_platform_window_hide(NativeWindow, &result);
    }

    void RequireNativeOwner()
    {
        if (Environment.CurrentManagedThreadId != _windowOwner)
            throw new NativeWindowException(WindowPlatformFailureReason.WrongOwner,
                "The window operation requires its UI owner thread.");
    }

    unsafe GpuWindowHandle GetNativeGpuHandle()
    {
        khaoz_platform_native_handles handles;
        int status = khaoz_platform_window_native_handles(NativeWindow, &handles);
        CheckNative(status, handles.result, "read presentation handles");
        _nativeWindowKind = (khaoz_platform_window_kind)handles.kind switch
        {
            khaoz_platform_window_kind.KHAOZ_PLATFORM_WINDOW_KIND_COCOA => GpuWindowKind.Cocoa,
            khaoz_platform_window_kind.KHAOZ_PLATFORM_WINDOW_KIND_WIN32 => GpuWindowKind.Win32,
            khaoz_platform_window_kind.KHAOZ_PLATFORM_WINDOW_KIND_X11 => GpuWindowKind.X11,
            khaoz_platform_window_kind.KHAOZ_PLATFORM_WINDOW_KIND_WAYLAND => GpuWindowKind.Wayland,
            _ => throw new NativeWindowHandleException(
                "The window did not return a recognized presentation handle."),
        };
        return new GpuWindowHandle(_nativeWindowKind, (nint)handles.window, (nint)handles.display);
    }

    unsafe khaoz_platform_metrics ReadNativeMetrics()
    {
        khaoz_platform_result result;
        khaoz_platform_metrics metrics;
        CheckNative(khaoz_platform_window_metrics(NativeWindow, &metrics, &result), result, "read window metrics");
        return metrics;
    }

    static bool HasNativeFlag(in khaoz_platform_metrics metrics, khaoz_platform_window_flag flag) =>
        (metrics.flags & (uint)flag) != 0;

    unsafe void RequestNativeForeground()
    {
        khaoz_platform_result result;
        if (_minimized) khaoz_platform_window_restore(NativeWindow, &result);
        khaoz_platform_window_focus(NativeWindow, &result);
    }

    unsafe void SetWindowSize(int width, int height, bool rememberIfInterrupted = false)
    {
        if (!UsesNativeWindow)
        {
            SilkWindow.Size = new Vector2D<int>(width, height);
            return;
        }
        khaoz_platform_result result;
        try
        {
            CheckNative(khaoz_platform_window_set_size(NativeWindow, width, height, &result), result, "resize window");
        }
        finally
        {
            RefreshNativeFullscreen();
            if (rememberIfInterrupted) _owed.SizeFrom = SourceAfterRequest();
        }
    }

    unsafe void SetWindowPosition(int x, int y, bool rememberIfInterrupted = false)
    {
        if (!UsesNativeWindow)
        {
            SilkWindow.Position = new Vector2D<int>(x, y);
            return;
        }
        if (_nativeWindowKind == GpuWindowKind.Wayland) return;

        khaoz_platform_result result;
        try
        {
            CheckNative(khaoz_platform_window_set_position(NativeWindow, x, y, &result), result, "move window");
        }
        finally
        {
            RefreshNativeFullscreen();
            if (rememberIfInterrupted) _owed.PositionFrom = SourceAfterRequest();
        }
    }

    OwedSource SourceAfterRequest() =>
        _windowMode == WindowMode.ExclusiveFullscreen ? OwedSource.FullscreenExit : OwedSource.None;

    void RealizeNativePlan(WindowModePlan plan)
    {
        if (plan.State == WindowStateTarget.Fullscreen) return;
        ulong interval = _nativeFullscreenInterval;
        SetNativeWindowBorder(plan.Border != WindowBorderTarget.Hidden);
        if (interval != _nativeFullscreenInterval) return;
        if (plan.Border == WindowBorderTarget.Hidden && plan.SetPosition)
        {
            // Windows rescales a window that moves to a display of another scale, so it grows on the one it covers.
            // The move after the size stays, because an X11 panel can hold the smaller window off the origin.
            SetWindowPosition(plan.X, plan.Y);
            if (interval != _nativeFullscreenInterval) return;
        }
        if (plan.SetSize) SetWindowSize(plan.Width, plan.Height);
        if (plan.SetPosition && interval == _nativeFullscreenInterval) SetWindowPosition(plan.X, plan.Y);
    }

    // SDL drops a size or position asked of a maximized window.
    unsafe void RestoreMaximizedNativeWindow()
    {
        _nativeMetrics = ReadNativeMetrics();
        if (NativeWindowMinimized ||
            HasNativeFlag(_nativeMetrics, khaoz_platform_window_flag.KHAOZ_PLATFORM_WINDOW_FULLSCREEN)) return;
        khaoz_platform_result result;
        try
        {
            CheckNative(khaoz_platform_window_restore(NativeWindow, &result), result, "restore window");
        }
        finally { RefreshNativeFullscreen(); }
    }

    unsafe void SetNativeWindowBorder(bool bordered)
    {
        khaoz_platform_result result;
        try
        {
            CheckNative(khaoz_platform_window_set_bordered(NativeWindow, bordered ? 1u : 0u, &result),
                result, "set window border");
            _nativeBorder = bordered ? WindowBorderTarget.Resizable : WindowBorderTarget.Hidden;
        }
        finally { RefreshNativeFullscreen(); }
    }

    unsafe khaoz_platform_display ReadNativeDisplay(uint id)
    {
        khaoz_platform_display display;
        int status = khaoz_platform_window_display(NativeWindow, id, null, 0, &display);
        if (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY ||
            display.result.reason == (uint)KHAOZ_PLATFORM_REASON_NO_DISPLAY)
            return display;
        CheckNative(status, display.result, "read display metrics");
        return display;
    }

    IReadOnlyList<MonitorInfo> EnumerateNativeMonitors() => ReadNativeMonitors().ConvertAll(entry => entry.Monitor);

    MonitorInfo? FindNativeMonitor(uint display)
    {
        foreach (var (id, monitor) in ReadNativeMonitors())
            if (id == display) return monitor;
        return null;
    }

    unsafe List<(uint Display, MonitorInfo Monitor)> ReadNativeMonitors()
    {
        khaoz_platform_result result;
        uint count;
        int status = khaoz_platform_window_displays(NativeWindow, null, 0, &count, &result);
        while (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY)
        {
            var ids = new uint[checked((int)count)];
            fixed (uint* data = ids)
                status = khaoz_platform_window_displays(NativeWindow, data, (uint)ids.Length, &count, &result);
            if (status != (int)KHAOZ_OK) continue;

            var monitors = new List<(uint, MonitorInfo)>(checked((int)count));
            for (int i = 0; i < count; i++)
            {
                var id = ids[i];
                var display = ReadNativeDisplay(id);
                if (display.display_id == 0) continue;
                var name = ReadNativeDisplayName(id, display.name_bytes);
                var bounds = display.bounds;
                monitors.Add((id, new(monitors.Count, name, bounds.x, bounds.y, bounds.width, bounds.height)));
            }
            return monitors;
        }

        CheckNative(status, result, "enumerate displays");
        return [];
    }

    unsafe string ReadNativeDisplayName(uint id, uint nameBytes)
    {
        var buffer = new byte[checked((int)nameBytes + 1)];
        khaoz_platform_display display;
        fixed (byte* data = buffer)
        {
            int status = khaoz_platform_window_display(NativeWindow, id, (sbyte*)data, (uint)buffer.Length, &display);
            if (status == (int)KHAOZ_OK) return Encoding.UTF8.GetString(buffer, 0, checked((int)display.name_bytes));
        }
        return $"Display {id}";
    }

    static (int Width, int Height) NativePrimaryScreenSize()
    {
        if (s_nativeWindows is not { Count: > 0 } windows) return (0, 0);
        var bounds = windows[0].ReadNativeDisplay(0).bounds;
        return (bounds.width, bounds.height);
    }

    static unsafe void CheckNative(int status, khaoz_platform_result result, string operation)
    {
        if (status == (int)KHAOZ_OK) return;
        var nativeReason = (khaoz_platform_reason)result.reason;
        var reason = nativeReason switch
        {
            KHAOZ_PLATFORM_REASON_NO_VIDEO_DRIVER => WindowPlatformFailureReason.NoVideoDriver,
            KHAOZ_PLATFORM_REASON_NO_DISPLAY => WindowPlatformFailureReason.NoDisplay,
            KHAOZ_PLATFORM_REASON_WRONG_OWNER => WindowPlatformFailureReason.WrongOwner,
            KHAOZ_PLATFORM_REASON_STALE_HANDLE => WindowPlatformFailureReason.StaleWindow,
            KHAOZ_PLATFORM_REASON_OPERATION_IN_PROGRESS => WindowPlatformFailureReason.OperationInProgress,
            KHAOZ_PLATFORM_REASON_WINDOW_LEASED => WindowPlatformFailureReason.WindowLeased,
            _ => WindowPlatformFailureReason.OperationFailed,
        };
        Span<sbyte> buffer = stackalloc sbyte[512];
        fixed (sbyte* bytes = buffer)
        {
            khaoz_last_error_message(bytes, (uint)buffer.Length);
            var detail = Marshal.PtrToStringUTF8((nint)bytes);
            var message = $"Could not {operation}. {detail}";
            if (nativeReason == KHAOZ_PLATFORM_REASON_NO_NATIVE_HANDLES)
                throw new NativeWindowHandleException(message);
            throw new NativeWindowException(reason, message);
        }
    }
}
