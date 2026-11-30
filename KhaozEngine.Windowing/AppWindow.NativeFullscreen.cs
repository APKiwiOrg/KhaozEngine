using KhaozEngine.Native.Interop;
using Silk.NET.Maths;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_platform_window_flag;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    WindowMode _nativeModeBeforeFullscreen;
    bool _nativeFullscreenObserved;
    bool _nativeFullscreenEntryPending;
    bool _nativeRestoreSizeOnExit;
    bool _nativeRestorePositionOnExit;

    unsafe void RequestNativeFullscreen(bool fullscreen)
    {
        khaoz_platform_result result;
        CheckNative(khaoz_platform_window_set_fullscreen(NativeWindow, fullscreen ? 1u : 0u, &result),
            result, fullscreen ? "enter fullscreen" : "leave fullscreen");
        var metrics = ReadNativeMetrics();
        bool visible = HasNativeFlag(metrics, KHAOZ_PLATFORM_WINDOW_VISIBLE);
        // SDL includes pending fullscreen flags in its hidden-window metrics.
        _nativeFullscreenEntryPending = fullscreen && !visible;
        if (visible)
            _nativeFullscreenObserved = HasNativeFlag(metrics, KHAOZ_PLATFORM_WINDOW_FULLSCREEN);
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
        if (_nativeFullscreenEntryPending)
        {
            if (fullscreen)
            {
                _nativeFullscreenEntryPending = false;
                _nativeFullscreenObserved = true;
            }
            return;
        }
        if (fullscreen == _nativeFullscreenObserved) return;
        _nativeFullscreenObserved = fullscreen;
        if (fullscreen == (_windowMode == WindowMode.ExclusiveFullscreen)) return;

        if (fullscreen)
        {
            RememberNativeFullscreenReturn();
            _windowMode = WindowMode.ExclusiveFullscreen;
            return;
        }

        _windowMode = _nativeModeBeforeFullscreen;
        if (_windowMode == WindowMode.Windowed) RestoreNativeWindowedGeometry();
        else ApplyWindowMode(_windowMode);
        _nativeMetrics = ReadNativeMetrics();
    }

    void RestoreNativeWindowedGeometry()
    {
        SetNativeWindowBorder(true);
        // SDL restores compositor-owned bounds on exit. Only explicit fullscreen edits override them.
        var bounds = _nativeMetrics.bounds;
        if (_nativeRestoreSizeOnExit) SetWindowSize(_windowedSize.X, _windowedSize.Y);
        else if (bounds.width > 0 && bounds.height > 0)
            _windowedSize = new Vector2D<int>(bounds.width, bounds.height);

        if (_nativeRestorePositionOnExit && _windowedPos is { } requested)
            SetWindowPosition(requested.X, requested.Y);
        else
            _windowedPos = new Vector2D<int>(bounds.x, bounds.y);
    }
}
