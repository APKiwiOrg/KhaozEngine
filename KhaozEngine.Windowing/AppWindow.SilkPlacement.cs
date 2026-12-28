using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using Silk.NET.GLFW;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Monitor = Silk.NET.Windowing.Monitor;

namespace KhaozEngine.Windowing;

public sealed partial class AppWindow
{
    /// <summary>Stands in for Silk's monitors and their origins, each at its own index, because reading them starts GLFW.</summary>
    internal Func<IReadOnlyList<(IMonitor Monitor, Vector2D<int> Origin)>>? SilkMonitorsForTests { get; set; }

    // Reading the bounds is a round trip to the X11 server, so the loop does it only after an event or while one can come.
    bool _silkWindowChanged = true;

    bool SilkWindowCanMove => WindowHandleKind != GpuWindowKind.Wayland;
    // GLFW reports an error for every position read on Wayland, and Silk keeps them all.
    Vector2D<int> SilkPosition => SilkWindowCanMove ? SilkWindow.Position : _bounds.Position;
    // Silk's state getter also sets the state its setter compares with, so it is only read in windowed mode.
    bool SilkShowsOwnBounds => _windowMode == WindowMode.Windowed && SilkWindow.WindowState != WindowState.Normal;

    void FollowSilkWindow()
    {
        if (_windowMode == WindowMode.Windowed && SilkWindow.WindowState == WindowState.Normal)
            _bounds.Follow(SilkWindow.Size, SilkPosition, WindowClock());
        else _bounds.Elsewhere();
    }

    /// <summary>Takes over what the player did to the window, once all events of a turn are in.</summary>
    void FollowSilkEvents()
    {
        // The time to answer ends without an event.
        bool reads = _silkWindowChanged || _bounds.Answers;
        _bounds.Turn(WindowClock());
        if (!reads) return;
        _silkWindowChanged = false;
        FollowSilkWindow();
    }

    void WatchSilkWindow(bool watch)
    {
        if (watch)
        {
            SilkWindow.Move += NoteSilkBounds;
            SilkWindow.Resize += NoteSilkBounds;
        }
        else
        {
            SilkWindow.Move -= NoteSilkBounds;
            SilkWindow.Resize -= NoteSilkBounds;
        }
    }

    void NoteSilkBounds(Vector2D<int> bounds) => _silkWindowChanged = true;

    void RequestSilkBounds(Vector2D<int>? size, Vector2D<int>? position)
    {
        FollowSilkWindow();
        _bounds.Ask(size, position);
        if (_windowMode != WindowMode.Windowed) return;
        if (size is { } newSize) SilkWindow.Size = newSize;
        if (position is { } newPosition) SilkWindow.Position = newPosition;
        _bounds.Told(WindowClock());
        FollowSilkWindow();
    }

    void ApplySilkMode(WindowMode mode, IMonitor? target = null)
    {
        FollowSilkWindow();
        // Exclusive fullscreen puts a maximized window back itself.
        bool restored = _windowMode == WindowMode.Windowed && mode != WindowMode.ExclusiveFullscreen && RestoreSilkWindow();
        if (mode == WindowMode.Windowed && _windowMode != WindowMode.Windowed) _bounds.KeepVisible(Monitors);
        var plan = ComputeWindowModePlan(mode, target is null ? CurrentMonitorBounds() : WorkArea(target));
        if (mode == WindowMode.ExclusiveFullscreen) SilkWindow.Monitor ??= Monitor.GetMainMonitor(_window);
        RealizePlan(plan, restored);
        // Silk's WindowState setter enters on the primary monitor, so the entry comes first.
        if (mode == WindowMode.ExclusiveFullscreen && target is { Index: > 0 }) SilkWindow.Monitor = target;
        _windowMode = mode;
        if (mode == WindowMode.Windowed) _bounds.Told(WindowClock());
        FollowSilkWindow();
    }

    /// <summary>Brings a minimized or maximized window back to its normal bounds, and tells whether it was asked to.</summary>
    bool RestoreSilkWindow()
    {
        bool restored = false;
        // macOS restores a maximized window with a toggle, so one that answers late is not asked again.
        if (SilkWindow.WindowState == WindowState.Minimized) Restore();
        if (SilkWindow.WindowState == WindowState.Maximized) Restore();
        if (restored) FollowSilkWindow();
        return restored;

        void Restore()
        {
            SilkWindow.WindowState = WindowState.Normal;
            restored = true;
        }
    }

    /// <summary>Writes a plan onto the Silk window: border, then state unless the window was just restored, then size and position.</summary>
    void RealizePlan(WindowModePlan plan, bool restored = false)
    {
        SilkWindow.WindowBorder = plan.Border == WindowBorderTarget.Hidden ? WindowBorder.Hidden : WindowBorder.Resizable;
        if (!restored)
            SilkWindow.WindowState = plan.State == WindowStateTarget.Fullscreen ? WindowState.Fullscreen : WindowState.Normal;
        if (plan.SetSize) SilkWindow.Size = new(plan.Width, plan.Height);
        if (plan.SetPosition) SilkWindow.Position = new(plan.X, plan.Y);
    }

    /// <summary>The bounds of windowed mode, or the window's own while it is maximized or minimized.</summary>
    (int X, int Y, int Width, int Height) SilkWindowedBounds()
    {
        FollowSilkWindow();
        if (SilkShowsOwnBounds) return (WindowX, WindowY, WindowWidth, WindowHeight);
        var (size, position) = (_bounds.Size, _bounds.Position);
        return SilkWindowCanMove ? (position.X, position.Y, size.X, size.Y) : (WindowX, WindowY, size.X, size.Y);
    }

    void ApplySilkDisplay(in DisplaySettings settings)
    {
        var read = WindowedDisplayBounds();
        var before = _windowMode;
        List<(int X, int Y, int Width, int Height)> covered = [];
        // Read before the mode change, which can take the window to another monitor.
        if (before != WindowMode.Windowed || settings.WindowMode != WindowMode.Windowed) covered.AddRange(CoveredSilkMonitor());
        if (before != WindowMode.Windowed) covered.Add((WindowX, WindowY, WindowWidth, WindowHeight));
        if (settings.WindowMode != WindowMode) ApplySilkMode(settings.WindowMode, SilkSnapshotMonitor(settings));

        var asked = SnapshotBounds.Asked(settings, before, covered, SilkFullscreenBounds(SilkMonitors));
        // A maximized window's own size is not the windowed one.
        bool resizes = asked.Size && (settings.Width, settings.Height) != (read.Width, read.Height);
        bool moves = asked.Position && (settings.X, settings.Y) != (read.X, read.Y);
        Vector2D<int>? size = resizes ? new(settings.Width, settings.Height) : null;
        var position = PlaceFrom(settings, asked, moves);
        if (size.HasValue || position.HasValue) RequestSilkBounds(size, position);
    }

    /// <summary>The monitor a snapshot takes the window to before it goes fullscreen, or null when it stays.</summary>
    IMonitor? SilkSnapshotMonitor(in DisplaySettings settings)
    {
        int index = FullscreenMonitorFor(settings, Monitors);
        return index < 0 ? null : SilkMonitors().ElementAt(index);
    }

    static (int X, int Y, int W, int H) WorkArea(IMonitor monitor)
    {
        var bounds = monitor.Bounds;
        return (bounds.Origin.X, bounds.Origin.Y, bounds.Size.X, bounds.Size.Y);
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
}
