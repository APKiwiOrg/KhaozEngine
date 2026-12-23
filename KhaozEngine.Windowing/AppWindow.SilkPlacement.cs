using System;
using System.Collections.Generic;
using Silk.NET.GLFW;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Monitor = Silk.NET.Windowing.Monitor;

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
        var before = _windowMode;
        List<(int X, int Y, int Width, int Height)> covered = [];
        if (before != WindowMode.Windowed) covered.AddRange([(WindowX, WindowY, WindowWidth, WindowHeight), .. CoveredSilkMonitor()]);
        bool ownPosition = IsKeptOwnPosition(settings) || HandsBackSilkPosition(settings);
        if (settings.WindowMode != WindowMode) ApplyWindowMode(settings.WindowMode);
        if (_windowMode != WindowMode.Windowed) covered.AddRange(CoveredSilkMonitor());

        var asked = SnapshotBounds.Asked(settings, before, covered, SilkFullscreenBounds(SilkMonitors));
        if (asked.Size) Resize(settings.Width, settings.Height);
        if (!asked.Position || ownPosition) return;
        // Clamp against the final size so a stale saved position on a now-gone monitor self-corrects.
        var size = WindowedSize;
        var (x, y) = WindowPlacement.ClampVisible(settings.X, settings.Y, size.X, size.Y, Monitors);
        MoveTo(x, y);
    }

    IEnumerable<IMonitor> SilkMonitors() => SilkMonitorsForTests?.Invoke() ?? Monitor.GetMonitors(_window);

    List<(int X, int Y, int Width, int Height)> CoveredSilkMonitor() =>
        SilkFullscreenBounds(() => (SilkWindow.Monitor ?? Monitor.GetMainMonitor(_window)) is { } monitor ? [monitor] : []);

    // Silk gives the work area as a monitor's bounds, and borderless covers that. Exclusive fullscreen covers the whole monitor.
    List<(int X, int Y, int Width, int Height)> SilkFullscreenBounds(Func<IEnumerable<IMonitor>> read)
    {
        List<(int X, int Y, int Width, int Height)> bounds = [];
        try
        {
            foreach (var monitor in read())
            {
                var work = monitor.Bounds;
                var origin = SilkMonitorOrigin(monitor);
                var size = monitor.VideoMode.Resolution ?? work.Size;
                bounds.Add((work.Origin.X, work.Origin.Y, work.Size.X, work.Size.Y));
                bounds.Add((origin.X, origin.Y, size.X, size.Y));
            }
        }
        catch { bounds.Clear(); }
        return bounds;
    }

    // Silk does not expose glfwGetMonitorPos, and a panel on the top or left edge moves the work area's origin.
    unsafe Vector2D<int> SilkMonitorOrigin(IMonitor monitor)
    {
        if ((SilkWindow.Native?.Glfw ?? 0) == 0) return monitor.Bounds.Origin;
        var glfw = GlfwProvider.GLFW.Value;
        var monitors = glfw.GetMonitors(out int count);
        if (monitor.Index < 0 || monitor.Index >= count) return monitor.Bounds.Origin;
        glfw.GetMonitorPos(monitors[monitor.Index], out int x, out int y);
        return new(x, y);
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
