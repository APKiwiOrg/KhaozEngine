using KhaozEngine.Native.Interop;
using Silk.NET.Maths;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_platform_window_flag;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    WindowMode _nativeModeBeforeFullscreen;
    bool _nativeFullscreenObserved;

    unsafe void RequestNativeFullscreen(bool fullscreen)
    {
        khaoz_platform_result result;
        CheckNative(khaoz_platform_window_set_fullscreen(NativeWindow, fullscreen ? 1u : 0u, &result),
            result, fullscreen ? "enter fullscreen" : "leave fullscreen");
        _nativeFullscreenObserved = HasNativeFlag(ReadNativeMetrics(), KHAOZ_PLATFORM_WINDOW_FULLSCREEN);
    }

    void ObserveNativeFullscreen(in khaoz_platform_metrics previous)
    {
        // SDL clears fullscreen on unmap and reapplies it when the window returns.
        if (_nativeClosed || _minimized || !HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_VISIBLE)) return;
        bool fullscreen = HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_FULLSCREEN);
        if (fullscreen == _nativeFullscreenObserved) return;
        _nativeFullscreenObserved = fullscreen;
        if (fullscreen == (_windowMode == WindowMode.ExclusiveFullscreen)) return;

        if (fullscreen)
        {
            _nativeModeBeforeFullscreen = _windowMode;
            if (_windowMode == WindowMode.Windowed && HasNativeFlag(previous, KHAOZ_PLATFORM_WINDOW_VISIBLE) &&
                previous.bounds.width > 0 && previous.bounds.height > 0)
            {
                _windowedSize = new Vector2D<int>(previous.bounds.width, previous.bounds.height);
                _windowedPos = new Vector2D<int>(previous.bounds.x, previous.bounds.y);
            }
            _windowMode = WindowMode.ExclusiveFullscreen;
        }
        else
        {
            _windowMode = _nativeModeBeforeFullscreen;
            ApplyWindowMode(_windowMode);
            _nativeMetrics = ReadNativeMetrics();
        }
    }
}
