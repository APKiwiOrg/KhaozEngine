using KhaozEngine.Native.Interop;
using Silk.NET.Maths;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_platform_reason;
using static KhaozEngine.Native.Interop.khaoz_platform_window_flag;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    WindowMode _nativeModeBeforeFullscreen;
    bool _nativeEntryMayComplete;
    bool _nativeRestoreSizeOnExit;
    bool _nativeRestorePositionOnExit;

    unsafe void ApplyNativeMode(WindowMode mode, WindowModePlan plan)
    {
        RequireNativeOwner();
        _nativeEntryMayComplete = false;
        bool entering = mode == WindowMode.ExclusiveFullscreen;
        if (entering != (_windowMode == WindowMode.ExclusiveFullscreen))
        {
            if (entering) RememberNativeFullscreenReturn();
            khaoz_platform_result result;
            int status = khaoz_platform_window_set_fullscreen(NativeWindow, entering ? 1u : 0u, &result);
            try
            {
                CheckNative(status, result, entering ? "enter fullscreen" : "leave fullscreen");
            }
            catch (NativeWindowException)
            {
                ReconcileNativeRequest(mode, result);
                throw;
            }
        }
        _windowMode = mode;
        RealizeNativePlan(plan);
    }

    unsafe void ShowNativeWindow()
    {
        RequireNativeOwner();
        khaoz_platform_result result;
        int status = khaoz_platform_window_show(NativeWindow, _launch.Hints.FocusOnShow ? 1u : 0u, &result);
        try
        {
            CheckNative(status, result, "show window");
        }
        finally
        {
            var metrics = ReadNativeMetrics();
            _shown = HasNativeFlag(metrics, KHAOZ_PLATFORM_WINDOW_VISIBLE);
            if (_windowMode == WindowMode.ExclusiveFullscreen)
            {
                if (!_shown)
                {
                    khaoz_platform_result cancel;
                    CheckNative(khaoz_platform_window_set_fullscreen(NativeWindow, 0, &cancel), cancel, "cancel hidden fullscreen");
                }
                ReconcileNativeRequest(WindowMode.ExclusiveFullscreen, result);
            }
        }
    }

    void ReconcileNativeRequest(WindowMode target, khaoz_platform_result result)
    {
        var metrics = ReadNativeMetrics();
        bool fullscreen = HasNativeFlag(metrics, KHAOZ_PLATFORM_WINDOW_VISIBLE) &&
            HasNativeFlag(metrics, KHAOZ_PLATFORM_WINDOW_FULLSCREEN);
        if (fullscreen) _windowMode = WindowMode.ExclusiveFullscreen;
        else if (target == WindowMode.ExclusiveFullscreen) RestoreNativeFullscreenMode(metrics.bounds);
        else FinishNativeExit(target);
        _nativeEntryMayComplete = !fullscreen && target == WindowMode.ExclusiveFullscreen &&
            result.reason == (uint)KHAOZ_PLATFORM_REASON_FULLSCREEN_UNRESOLVED;
    }

    void FinishNativeExit(WindowMode target)
    {
        _windowMode = target;
        ApplyWindowMode(target);
    }

    void RememberNativeFullscreenReturn()
    {
        _nativeModeBeforeFullscreen = _windowMode;
        _nativeRestoreSizeOnExit = false;
        _nativeRestorePositionOnExit = false;
    }

    void ObserveNativeFullscreen()
    {
        // SDL clears fullscreen on unmap and reapplies it when the window returns.
        if (_nativeClosed || _minimized || !HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_VISIBLE)) return;
        bool fullscreen = HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_FULLSCREEN);
        if (fullscreen == (_windowMode == WindowMode.ExclusiveFullscreen)) return;

        if (fullscreen)
        {
            if (!_nativeEntryMayComplete) RememberNativeFullscreenReturn();
            _nativeEntryMayComplete = false;
            _windowMode = WindowMode.ExclusiveFullscreen;
            return;
        }
        RestoreNativeFullscreenMode(_nativeMetrics.bounds);
    }

    void RestoreNativeFullscreenMode(in khaoz_platform_rect bounds)
    {
        _windowMode = _nativeModeBeforeFullscreen;
        if (_windowMode == WindowMode.Windowed) RestoreNativeWindowedGeometry(bounds);
        else ApplyWindowMode(_windowMode);
        _nativeRestoreSizeOnExit = false;
        _nativeRestorePositionOnExit = false;
        _nativeMetrics = ReadNativeMetrics();
    }

    void RestoreNativeWindowedGeometry(in khaoz_platform_rect bounds)
    {
        SetNativeWindowBorder(true);
        // SDL restores compositor-owned bounds on exit. Only explicit fullscreen edits override them.
        if (_nativeRestoreSizeOnExit) SetWindowSize(_windowedSize.X, _windowedSize.Y);
        else if (bounds.width > 0 && bounds.height > 0)
            _windowedSize = new Vector2D<int>(bounds.width, bounds.height);

        if (_nativeRestorePositionOnExit && _windowedPos is { } requested)
            SetWindowPosition(requested.X, requested.Y);
        else
            _windowedPos = new Vector2D<int>(bounds.x, bounds.y);
    }
}
