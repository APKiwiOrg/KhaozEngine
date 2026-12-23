using System;
using System.Collections.Generic;
using Silk.NET.Windowing;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    /// <summary>Stands in for Silk's monitor list, which starts GLFW.</summary>
    internal Func<IEnumerable<IMonitor>>? SilkMonitorsForTests { get; set; }

    void ApplySilkMode(WindowMode mode)
    {
        if (_windowMode == WindowMode.Windowed) LeaveSilkWindowed(mode);
        else if (mode == WindowMode.Windowed) _owed.LeaveFullscreen(SilkWindow.Size, SilkWindow.Position);
        if (mode == WindowMode.BorderlessFullscreen) _owed.CoverDisplay();

        var plan = ComputeWindowModePlan(mode, CurrentMonitorBounds());
        if (mode == WindowMode.ExclusiveFullscreen) SilkWindow.Monitor ??= Monitor.GetMainMonitor(_window);
        RealizePlan(plan);
        _windowMode = mode;
    }

    // The place is read while the window still has its border, because on macOS the client area moves without one.
    void LeaveSilkWindowed(WindowMode mode)
    {
        _owed.SettleExit(SilkWindow.Size, SilkWindow.Position);
        _owed.EndTrip();
        if (mode == WindowMode.Windowed) return;
        // Exclusive fullscreen puts a maximized window back itself. One that was then minimized takes two restores.
        for (int i = 0; i < 2 && mode == WindowMode.BorderlessFullscreen &&
            SilkWindow.WindowState is WindowState.Maximized or WindowState.Minimized; i++)
            SilkWindow.WindowState = WindowState.Normal;
        if (SilkWindow.WindowState == WindowState.Normal) _owed.KeepOwnPosition(SilkWindow.Size, SilkWindow.Position);
    }

    void ApplySilkDisplay(in DisplaySettings settings)
    {
        bool asksPosition = settings.HasPosition && !IsKeptOwnPosition(settings) && !HandsBackSilkPosition(settings);
        if (settings.WindowMode != WindowMode) ApplyWindowMode(settings.WindowMode);
        if (settings.Width > 0 && settings.Height > 0) Resize(settings.Width, settings.Height);
        if (!asksPosition) return;
        // Clamp against the final size so a stale saved position on a now-gone monitor self-corrects.
        var (x, y) = WindowPlacement.ClampVisible(settings.X, settings.Y, WindowWidth, WindowHeight, Monitors);
        MoveTo(x, y);
    }

    // The window's own position is no request while it is on a display. A minimized window's says nothing about its place.
    bool HandsBackSilkPosition(in DisplaySettings settings)
    {
        if (UsesNativeWindow || _windowMode != WindowMode.Windowed || (settings.X, settings.Y) != (WindowX, WindowY)) return false;
        if (SilkWindow.WindowState != WindowState.Minimized)
        {
            bool sized = settings.Width > 0 && settings.Height > 0;
            var visible = WindowPlacement.ClampVisible(settings.X, settings.Y,
                sized ? settings.Width : WindowWidth, sized ? settings.Height : WindowHeight, Monitors);
            if (visible != (settings.X, settings.Y)) return false;
        }
        _owed.HandBackPosition(new(settings.X, settings.Y));
        return true;
    }
}
