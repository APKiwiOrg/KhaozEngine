using KhaozEngine.Native.Interop;
using Silk.NET.Maths;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_platform_window_flag;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    WindowMode _nativeModeBeforeFullscreen;
    bool _nativeFullscreenObserved;
    bool _nativeRestoreSizeOnExit;
    bool _nativeRestorePositionOnExit;

    unsafe void RequestNativeFullscreen(bool fullscreen)
    {
        khaoz_platform_result result;
        CheckNative(khaoz_platform_window_set_fullscreen(NativeWindow, fullscreen ? 1u : 0u, &result),
            result, fullscreen ? "enter fullscreen" : "leave fullscreen");
        var metrics = ReadNativeMetrics();
        // SDL includes pending fullscreen flags in its hidden-window metrics.
        if (HasNativeFlag(metrics, KHAOZ_PLATFORM_WINDOW_VISIBLE))
            _nativeFullscreenObserved = HasNativeFlag(metrics, KHAOZ_PLATFORM_WINDOW_FULLSCREEN);
    }

    void ResolveNativeFullscreenOnShow()
    {
        if (_windowMode != WindowMode.ExclusiveFullscreen) return;
        var metrics = ReadNativeMetrics();
        _nativeFullscreenObserved = HasNativeFlag(metrics, KHAOZ_PLATFORM_WINDOW_FULLSCREEN);
        if (!_nativeFullscreenObserved)
            RestoreNativeFullscreenMode(metrics.bounds);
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
        if (fullscreen == _nativeFullscreenObserved) return;
        _nativeFullscreenObserved = fullscreen;
        if (fullscreen == (_windowMode == WindowMode.ExclusiveFullscreen)) return;

        if (fullscreen)
        {
            RememberNativeFullscreenReturn();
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
