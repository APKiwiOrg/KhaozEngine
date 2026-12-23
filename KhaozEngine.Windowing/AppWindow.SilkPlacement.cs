using System;
using System.Collections.Generic;
using System.Linq;
using Silk.NET.GLFW;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Monitor = Silk.NET.Windowing.Monitor;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    /// <summary>Stands in for Silk's monitors and their origins, each at its own index, because reading them starts GLFW.</summary>
    internal Func<IReadOnlyList<(IMonitor Monitor, Vector2D<int> Origin)>>? SilkMonitorsForTests { get; set; }

    void ApplySilkMode(WindowMode mode)
    {
        bool restored = false;
        if (_windowMode == WindowMode.Windowed) restored = LeaveSilkWindowed(mode);
        // Minimized on Windows it has no size and covers nothing. Silk's state getter is not asked, because it changes what the setter does.
        else if (mode == WindowMode.Windowed && SilkWindow.Size is { X: > 0, Y: > 0 } covered)
            _owed.LeaveFullscreen(covered, SilkWindow.Position);
        if (mode == WindowMode.BorderlessFullscreen) _owed.CoverDisplay();

        var plan = ComputeWindowModePlan(mode, CurrentMonitorBounds());
        if (mode == WindowMode.ExclusiveFullscreen) SilkWindow.Monitor ??= Monitor.GetMainMonitor(_window);
        RealizePlan(plan, restored);
        _windowMode = mode;
    }

    /// <summary>Reads the window's own place for a trip out of windowed mode, and tells whether that restored the window.</summary>
    bool LeaveSilkWindowed(WindowMode mode)
    {
        bool restored = false;
        // Exclusive fullscreen puts a maximized window back itself.
        if (mode == WindowMode.BorderlessFullscreen)
        {
            // macOS restores a maximized window with a toggle, so one that answers late is not asked again.
            if (SilkWindow.WindowState == WindowState.Minimized) Restore();
            if (SilkWindow.WindowState == WindowState.Maximized) Restore();
        }

        // Only a window in its normal state can still be on its way back from fullscreen.
        bool normal = SilkWindow.WindowState == WindowState.Normal;
        if (normal) _owed.SettleExit(SilkWindow.Size, SilkWindow.Position);
        else _owed.ForgetExit();
        _owed.EndTrip();
        // Read while the window still has its border, because on macOS the client area moves without one.
        if (normal && mode != WindowMode.Windowed) _owed.KeepOwnPosition(SilkWindow.Size, SilkWindow.Position);
        return restored;

        void Restore()
        {
            SilkWindow.WindowState = WindowState.Normal;
            restored = true;
        }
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
        var size = asked.Size ? new(settings.Width, settings.Height) : WindowedSize;
        var (x, y) = WindowPlacement.ClampVisible(settings.X, settings.Y, size.X, size.Y, Monitors);
        MoveTo(x, y);
    }

    IEnumerable<IMonitor> SilkMonitors() =>
        SilkMonitorsForTests?.Invoke().Select(entry => entry.Monitor) ?? Monitor.GetMonitors(_window);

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
        if (SilkMonitorsForTests?.Invoke() is { } monitorsForTests) return monitorsForTests[monitor.Index].Origin;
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
        if (UsesNativeWindow || (settings.X, settings.Y) != (WindowX, WindowY)) return false;
        // In fullscreen only Windows gives a minimized window another place, and it has no size there.
        if (_windowMode != WindowMode.Windowed) return WindowWidth <= 0 || WindowHeight <= 0;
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
