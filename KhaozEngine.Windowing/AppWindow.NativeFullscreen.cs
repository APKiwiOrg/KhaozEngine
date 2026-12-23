using KhaozEngine.Native.Interop;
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

    unsafe void ApplyNativeMode(WindowMode mode)
    {
        RequireNativeOwner();
        _nativeMetrics = ReadNativeMetrics();
        _nativeDesiredMode = mode;
        if (_windowMode == WindowMode.Windowed) _owed.EndTrip();
        if (NativeRequestWaits)
        {
            _owed.Mode = mode;
            return;
        }
        ObserveNativeFullscreen();
        bool entering = mode == WindowMode.ExclusiveFullscreen;
        if (entering && _windowMode == WindowMode.Windowed && _owed.ComesFromWindow) ReadNativeBoundsBeforeEntry();
        bool changesMode = entering != (_windowMode == WindowMode.ExclusiveFullscreen);
        bool cancels = !changesMode && _nativeOutstandingFullscreen.HasValue;
        if (changesMode || cancels)
        {
            if (entering && changesMode) _nativeModeBeforeFullscreen = _windowMode;
            khaoz_platform_result result;
            int status = khaoz_platform_window_set_fullscreen(NativeWindow, entering ? 1u : 0u, &result);
            bool unresolved = IsUnresolvedFullscreen(result);
            if (changesMode && unresolved) _nativeOutstandingFullscreen = entering;
            try
            {
                // The assigned mode already holds, so an unconfirmed cancellation only keeps the compensation.
                if (!(cancels && unresolved))
                    CheckNative(status, result, entering ? "enter fullscreen" : "leave fullscreen");
            }
            catch (NativeWindowException)
            {
                ReconcileNativeRequest(mode);
                throw;
            }
            if (cancels)
            {
                ReconcileNativeRequest(mode);
                return;
            }
            _nativeOutstandingFullscreen = null;
        }
        if (entering)
        {
            _windowMode = WindowMode.ExclusiveFullscreen;
            _nativeMetrics = ReadNativeMetrics();
        }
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
                if (IsUnresolvedFullscreen(result)) _nativeOutstandingFullscreen = true;
                ReconcileNativeRequest(WindowMode.ExclusiveFullscreen);
            }
            else ObserveNativeFullscreen();
        }
    }

    static bool IsUnresolvedFullscreen(khaoz_platform_result result) =>
        result.reason == (uint)KHAOZ_PLATFORM_REASON_FULLSCREEN_UNRESOLVED;

    void ReconcileNativeRequest(WindowMode target)
    {
        _nativeMetrics = ReadNativeMetrics();
        // SDL events carry no request ID, so only backend settlement retires a request that produced no edge.
        if (!HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_FULLSCREEN_UNSETTLED))
            _nativeOutstandingFullscreen = null;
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

    void LeaveNativeFullscreen(WindowMode mode)
    {
        // SDL's Wayland driver reports the exit with the new size, and every window at its display's origin.
        if (_windowMode == WindowMode.ExclusiveFullscreen && NativeWindowCanMove)
        {
            var display = CurrentMonitorBounds();
            _owed.LeaveFullscreen(new(display.W, display.H), new(display.X, display.Y));
        }
        else if (_windowMode == WindowMode.BorderlessFullscreen && mode == WindowMode.Windowed && NativeWindowCanMove)
            _owed.LeaveFullscreen(NativeSize, NativePosition);
        _windowMode = mode;
    }

    void FinishNativeExit(WindowMode mode)
    {
        LeaveNativeFullscreen(mode);
        try { RealizeNativeMode(mode, CurrentMonitorBounds()); }
        catch (NativeWindowException) when (_windowMode != WindowMode.ExclusiveFullscreen)
        {
            _windowMode = _nativeBorder == WindowBorderTarget.Hidden ? WindowMode.BorderlessFullscreen : WindowMode.Windowed;
            throw;
        }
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
        SettleNativeExit();
    }

    void AcceptNativeFullscreenEdge(bool fullscreen)
    {
        ++_nativeFullscreenInterval;
        bool requested = _nativeOutstandingFullscreen == fullscreen;
        _nativeOutstandingFullscreen = null;
        if (fullscreen)
        {
            if (_windowMode == WindowMode.Windowed) _owed.EndTrip();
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
        LeaveNativeFullscreen(_nativeModeBeforeFullscreen);
        if (_windowMode != WindowMode.Windowed)
        {
            FinishNativeExit(_windowMode);
            return;
        }
        ulong interval = _nativeFullscreenInterval;
        SetNativeWindowBorder(true);
        if (interval != _nativeFullscreenInterval) return;
        var (size, position) = (_owed.SizeForExit, _owed.PositionForExit);
        _owed.FollowWindow();
        if (size.HasValue || (position.HasValue && NativeWindowCanMove)) RestoreMaximizedNativeWindow();
        if (size is { } kept && interval == _nativeFullscreenInterval) SetWindowSize(kept.X, kept.Y);
        if (position is { } place && interval == _nativeFullscreenInterval) SetWindowPosition(place.X, place.Y);
    }
}
