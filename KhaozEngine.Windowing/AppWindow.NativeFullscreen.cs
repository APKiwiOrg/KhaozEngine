using KhaozEngine.Native.Interop;
using Silk.NET.Maths;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_platform_reason;
using static KhaozEngine.Native.Interop.khaoz_platform_window_flag;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    WindowMode _nativeModeBeforeFullscreen;
    WindowMode _nativeDesiredMode;
    bool? _nativeOutstandingFullscreen;
    ulong _nativeFullscreenInterval;
    bool _nativeRestoreSizeOnExit;
    bool _nativeRestorePositionOnExit;

    unsafe void ApplyNativeMode(WindowMode mode)
    {
        RequireNativeOwner();
        _nativeMetrics = ReadNativeMetrics();
        _nativeDesiredMode = mode;
        ObserveNativeFullscreen();
        bool entering = mode == WindowMode.ExclusiveFullscreen;
        bool changesMode = entering != (_windowMode == WindowMode.ExclusiveFullscreen);
        bool supersedes = _nativeOutstandingFullscreen is { } outstanding && outstanding != entering;
        if (changesMode || supersedes)
        {
            if (entering && changesMode) _nativeModeBeforeFullscreen = _windowMode;
            // SDL can acknowledge a cancellation before the original configure arrives.
            bool? late = changesMode ? null : _nativeOutstandingFullscreen;
            khaoz_platform_result result;
            int status = khaoz_platform_window_set_fullscreen(NativeWindow, entering ? 1u : 0u, &result);
            try
            {
                CheckNative(status, result, entering ? "enter fullscreen" : "leave fullscreen");
            }
            catch (NativeWindowException)
            {
                _nativeOutstandingFullscreen = late ?? UnresolvedDirection(entering, result);
                ReconcileNativeRequest(mode);
                throw;
            }
            _nativeOutstandingFullscreen = late;
        }
        if (entering) _windowMode = WindowMode.ExclusiveFullscreen;
        else FinishNativeExit(mode);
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
            _nativeMetrics = ReadNativeMetrics();
            _shown = HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_VISIBLE);
            if (_windowMode == WindowMode.ExclusiveFullscreen)
            {
                if (!_shown)
                {
                    khaoz_platform_result cancel;
                    CheckNative(khaoz_platform_window_set_fullscreen(NativeWindow, 0, &cancel), cancel, "cancel hidden fullscreen");
                }
                _nativeOutstandingFullscreen = UnresolvedDirection(true, result);
                ReconcileNativeRequest(WindowMode.ExclusiveFullscreen);
            }
            else ObserveNativeFullscreen();
        }
    }

    static bool? UnresolvedDirection(bool direction, khaoz_platform_result result) =>
        result.reason == (uint)KHAOZ_PLATFORM_REASON_FULLSCREEN_UNRESOLVED ? direction : null;

    void ReconcileNativeRequest(WindowMode target)
    {
        _nativeMetrics = ReadNativeMetrics();
        bool fullscreen = HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_VISIBLE) &&
            HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_FULLSCREEN);
        if (_nativeOutstandingFullscreen == fullscreen)
        {
            AcceptNativeFullscreenEdge(fullscreen);
            return;
        }
        if (fullscreen) _windowMode = WindowMode.ExclusiveFullscreen;
        else if (target == WindowMode.ExclusiveFullscreen) RestoreNativeFullscreenMode();
        else FinishNativeExit(target);
    }

    void FinishNativeExit(WindowMode mode)
    {
        _windowMode = mode;
        RealizeNativePlan(ComputeWindowModePlan(mode));
    }

    void RefreshNativeFullscreen()
    {
        _nativeMetrics = ReadNativeMetrics();
        ObserveNativeFullscreen();
    }

    void ObserveNativeFullscreen()
    {
        // SDL clears fullscreen on unmap and reapplies it when the window returns.
        if (_nativeClosed || HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_MINIMIZED)) return;
        bool fullscreen = HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_FULLSCREEN);
        if (HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_VISIBLE) &&
            fullscreen != (_windowMode == WindowMode.ExclusiveFullscreen))
            AcceptNativeFullscreenEdge(fullscreen);
        if (_windowMode != WindowMode.Windowed) return;
        var bounds = _nativeMetrics.bounds;
        if (bounds.width == _windowedSize.X && bounds.height == _windowedSize.Y)
            _nativeRestoreSizeOnExit = false;
        if (_windowedPos is { } position && bounds.x == position.X && bounds.y == position.Y)
            _nativeRestorePositionOnExit = false;
    }

    void AcceptNativeFullscreenEdge(bool fullscreen)
    {
        ++_nativeFullscreenInterval;
        bool requested = _nativeOutstandingFullscreen == fullscreen;
        _nativeOutstandingFullscreen = null;
        if (fullscreen)
        {
            if (_windowMode != WindowMode.ExclusiveFullscreen)
                _nativeModeBeforeFullscreen = _windowMode;
            _windowMode = WindowMode.ExclusiveFullscreen;
            if (requested && _nativeDesiredMode != WindowMode.ExclusiveFullscreen)
                ApplyWindowMode(_nativeDesiredMode);
        }
        else if (requested && _nativeDesiredMode != WindowMode.ExclusiveFullscreen)
            FinishNativeExit(_nativeDesiredMode);
        else
        {
            RestoreNativeFullscreenMode();
            if (requested && _windowMode != WindowMode.ExclusiveFullscreen)
                ApplyWindowMode(_nativeDesiredMode);
        }
    }

    void RestoreNativeFullscreenMode()
    {
        _windowMode = _nativeModeBeforeFullscreen;
        if (_windowMode != WindowMode.Windowed)
        {
            FinishNativeExit(_windowMode);
            return;
        }
        ulong interval = _nativeFullscreenInterval;
        SetNativeWindowBorder(true);
        if (interval != _nativeFullscreenInterval) return;
        var bounds = _nativeMetrics.bounds;
        if (_nativeRestoreSizeOnExit) SetWindowSize(_windowedSize.X, _windowedSize.Y);
        else if (bounds.width > 0 && bounds.height > 0)
            _windowedSize = new Vector2D<int>(bounds.width, bounds.height);

        if (interval != _nativeFullscreenInterval) return;
        if (_nativeRestorePositionOnExit && _windowedPos is { } requested)
            SetWindowPosition(requested.X, requested.Y);
        else
            _windowedPos = new Vector2D<int>(_nativeMetrics.bounds.x, _nativeMetrics.bounds.y);
    }
}
