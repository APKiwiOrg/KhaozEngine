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
    // The display the next borderless fullscreen covers instead of the window's own.
    uint? _coverDisplay;

    // SDL's wait for the exit ran out, and borderless follows when the exit lands.
    bool NativeExitAwaitsBorderless => _windowMode == WindowMode.ExclusiveFullscreen &&
        _nativeOutstandingFullscreen == false && _nativeDesiredMode == WindowMode.BorderlessFullscreen;

    void ApplyNativeMode(WindowMode mode, uint? display = null)
    {
        RequireNativeOwner();
        _nativeMetrics = ReadNativeMetrics();
        _nativeDesiredMode = mode;
        _planAnswer.Stop();
        // Borderless asked again keeps the display of an exit that is still open.
        if (mode != WindowMode.BorderlessFullscreen || _nativeOutstandingFullscreen != false) _coverDisplay = null;
        if (NativeRequestWaits)
        {
            // Set before the mode, which otherwise takes the display of a place asked for earlier.
            if (display is { } later) _waiting.Display = new(later, Centres: false);
            WaitForNativeMode(mode);
            EndNativeWait(NativeRequest.Mode);
        }
        else
        {
            if (display is { } now) GoToNativeDisplay(now, mode);
            ChangeNativeMode(mode);
        }
    }

    unsafe void ChangeNativeMode(WindowMode mode)
    {
        ObserveNativeFullscreen();
        bool entering = mode == WindowMode.ExclusiveFullscreen;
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
            _nativeMetrics = ReadNativeMetrics();
        }
        if (entering) TakeNativeFullscreen();
        else FinishNativeExit(mode);
    }

    void TakeNativeFullscreen()
    {
        if (_windowMode == WindowMode.Windowed) _bounds.OweUnanswered();
        _windowMode = WindowMode.ExclusiveFullscreen;
        FollowNativeWindow();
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
        if (fullscreen) TakeNativeFullscreen();
        else if (target == WindowMode.ExclusiveFullscreen) RestoreNativeFullscreenMode();
        else FinishNativeExit(target);
    }

    void FinishNativeExit(WindowMode mode)
    {
        bool windowed = _windowMode == WindowMode.Windowed;
        _systemPutsBack = _windowMode == WindowMode.ExclusiveFullscreen && _nativeModeBeforeFullscreen == WindowMode.Windowed;
        ulong interval = _nativeFullscreenInterval;
        try
        {
            // The player can have maximized the window on another display, so its normal bounds are read on the way.
            bool putBack = NativeWindowMaximized && (windowed || _systemPutsBack);
            bool returns = mode == WindowMode.Windowed && !windowed;
            _windowMode = putBack ? WindowMode.Windowed : mode;
            if (returns && !putBack) _bounds.Return();
            RestoreMaximizedNativeWindow();
            if (interval != _nativeFullscreenInterval) return;
            _windowMode = mode;
            if (returns && putBack) TakePutBackBounds();
            RealizeNativeMode(mode, TakeCoveredBounds());
        }
        catch (NativeWindowException) when (_windowMode != WindowMode.ExclusiveFullscreen)
        {
            _windowMode = _nativeBorder == WindowBorderTarget.Hidden ? WindowMode.BorderlessFullscreen : WindowMode.Windowed;
            throw;
        }
    }

    (int X, int Y, int W, int H) TakeCoveredBounds()
    {
        uint? display = _coverDisplay;
        _coverDisplay = null;
        return display is { } id && FindNativeMonitor(id) is { } monitor
            ? (monitor.X, monitor.Y, monitor.Width, monitor.Height) : CurrentMonitorBounds();
    }

    void RefreshNativeFullscreen()
    {
        _nativeMetrics = ReadNativeMetrics();
        ObserveNativeFullscreen();
    }

    void ObserveNativeFullscreen()
    {
        if (_nativeClosed) return;
        bool fullscreen = HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_FULLSCREEN);
        // SDL clears fullscreen on unmap and reapplies it when the window returns.
        if (!NativeWindowMinimized && HasNativeFlag(_nativeMetrics, KHAOZ_PLATFORM_WINDOW_VISIBLE) &&
            fullscreen != (_windowMode == WindowMode.ExclusiveFullscreen))
            AcceptNativeFullscreenEdge(fullscreen);
        FollowNativeWindow();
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
            TakeNativeFullscreen();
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
        if (_nativeModeBeforeFullscreen != WindowMode.Windowed)
        {
            FinishNativeExit(_nativeModeBeforeFullscreen);
            return;
        }
        ulong interval = _nativeFullscreenInterval;
        bool returns = _windowMode == WindowMode.ExclusiveFullscreen;
        _windowMode = WindowMode.Windowed;
        SetNativeWindowBorder(true);
        if (interval != _nativeFullscreenInterval) return;
        if (returns) TakePutBackBounds();
        // The system puts the window back, so only what was asked for meanwhile is sent.
        if (!_bounds.Owes) return;
        RestoreMaximizedNativeWindow();
        _systemPutsBack = false;
        ApplyNativePlan(SendNativeBounds, () => HasWindowedBounds);
    }

    // The system can put a window back where its display was. A maximized one is on a display that is there.
    void TakePutBackBounds()
    {
        _bounds.Return(putBack: true);
        if (NativeWindowCanMove && !NativeWindowMaximized) _bounds.KeepVisible(EnumerateNativeMonitors());
    }
}
