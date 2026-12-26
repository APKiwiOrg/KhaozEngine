using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using KhaozEngine.Native.Interop;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowDisposalTests
{
    // Only a real Win32 window has a maximized state and a measurable frame, so Windows replays on its own driver.
    [NativeFact]
    public Task Native_host_state_names_what_the_window_shows() =>
        Run("host-state", OperatingSystem.IsWindows() ? "windows" : "offscreen");

    internal static void ReplayHostState()
    {
        using var window = CreateWindow("host state replay");
        if (!OperatingSystem.IsWindows()) EnableFullscreenControls();
        window.Show();
        var framed = (HostWindowState.Normal, WindowBorderTarget.Resizable);
        Assert.Equal(framed, window.HostState);
        var attached = window.AttachedMonitorBounds;
        Assert.NotNull(attached);
        Assert.Contains(window.Monitors, monitor => (monitor.X, monitor.Y, monitor.Width, monitor.Height) == attached);

        window.WindowMode = WindowMode.BorderlessFullscreen;
        Assert.Equal((HostWindowState.Normal, WindowBorderTarget.Hidden), window.HostState);
        Assert.Equal(attached, (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(0, Win32Frame(window));
            ShowWindow(Win32Handle(window), 6);
            Assert.Equal(HostWindowState.Minimized, window.HostState.State);
            ShowWindow(Win32Handle(window), 9);
            Assert.Equal((HostWindowState.Normal, WindowBorderTarget.Hidden), window.HostState);
            Assert.Equal(attached, (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight));
            Assert.Equal(0, Win32Frame(window));
        }

        window.WindowMode = WindowMode.ExclusiveFullscreen;
        Assert.Equal((HostWindowState.Fullscreen, WindowBorderTarget.Hidden), window.HostState);
        window.WindowMode = WindowMode.Windowed;
        Assert.Equal(framed, window.HostState);

        if (OperatingSystem.IsWindows()) ReplayWin32States(window);
        else
        {
            ReplayScaledDisplays(window);
            uint id = Window("host state replay");
            ReplayMaximizedWindow(window, id);
            Fullscreen(id, true);
            Assert.Equal(WindowMode.Windowed, window.WindowMode);
            Assert.Equal(HostWindowState.Fullscreen, window.HostState.State);
            Fullscreen(id, false);
            Minimized(id, true);
            Assert.Equal(HostWindowState.Minimized, window.HostState.State);
            window.WindowMode = WindowMode.BorderlessFullscreen;
            window.MoveToMonitor(0);
            Assert.Equal(HostWindowState.Minimized, window.HostState.State);
        }
    }

    static void ReplayScaledDisplays(AppWindow window)
    {
        AddScaledDisplay(1.5f);
        var monitors = window.Monitors;
        Assert.Equal(2, monitors.Count);
        window.Resize(400, 300);
        // The window is on the first display, and grown in place it would lie mostly on the second.
        var windowed = (X: monitors[1].X - 300, Y: 40, Width: 400, Height: 300);
        window.MoveTo(windowed.X, windowed.Y);
        window.Resize(windowed.Width, windowed.Height);

        window.WindowMode = WindowMode.BorderlessFullscreen;
        AssertCovers(monitors[0], window);
        window.WindowMode = WindowMode.Windowed;
        Assert.Equal(windowed, (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight));

        window.WindowMode = WindowMode.BorderlessFullscreen;
        window.MoveToMonitor(1);
        AssertCovers(monitors[1], window);
        window.WindowMode = WindowMode.Windowed;
        Assert.Equal((400, 300), (window.WindowWidth, window.WindowHeight));
        Assert.Equal(1, window.CurrentMonitorIndex);
    }

    static void ReplayMaximizedWindow(AppWindow window, uint id)
    {
        var monitors = window.Monitors;
        var windowed = (X: 60, Y: 40, Width: 400, Height: 300);
        window.MoveTo(windowed.X, windowed.Y);
        window.Resize(windowed.Width, windowed.Height);

        Maximize(id);
        Assert.Equal(HostWindowState.Maximized, window.HostState.State);
        window.WindowMode = WindowMode.BorderlessFullscreen;
        AssertCovers(monitors[0], window);
        window.WindowMode = WindowMode.Windowed;
        Assert.Equal(windowed, (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight));

        Maximize(id);
        window.WindowMode = WindowMode.ExclusiveFullscreen;
        window.MoveToMonitor(0);
        AssertCovers(monitors[0], window);
        window.WindowMode = WindowMode.Windowed;
        Assert.Equal((windowed.Width, windowed.Height), (window.WindowWidth, window.WindowHeight));

        Maximize(id);
        window.MoveToMonitor(1);
        Assert.Equal(WindowPlacement.CenterOn(monitors[1], windowed.Width, windowed.Height), (window.WindowX, window.WindowY));

        window.WindowMode = WindowMode.BorderlessFullscreen;
        Maximize(id);
        window.MoveToMonitor(0);
        AssertCovers(monitors[0], window);
        window.WindowMode = WindowMode.Windowed;
    }

    static void AssertCovers(MonitorInfo monitor, AppWindow window) =>
        Assert.Equal((monitor.X, monitor.Y, monitor.Width, monitor.Height),
            (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight));

    static void ReplayWin32States(AppWindow window)
    {
        Assert.Equal(CaptionAndSizingFrame, Win32Frame(window));
        foreach (var (command, state) in new[]
        {
            (3, HostWindowState.Maximized), (9, HostWindowState.Normal), (6, HostWindowState.Minimized), (9, HostWindowState.Normal),
        })
        {
            ShowWindow(Win32Handle(window), command);
            Assert.Equal(state, window.HostState.State);
            if (state != HostWindowState.Minimized) Assert.Equal(WindowBorderTarget.Resizable, window.HostState.Border);
        }

        var framed = (HostWindowState.Normal, WindowBorderTarget.Resizable);
        var size = (Width: 480, Height: 320);
        window.Resize(size.Width, size.Height);
        int monitor = window.CurrentMonitorIndex;
        foreach (var mode in new[] { WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen })
        {
            MaximizeWin32(window);
            window.WindowMode = mode;
            AssertCovers(window.Monitors[monitor], window);
            window.WindowMode = WindowMode.Windowed;
            Assert.Equal(framed, window.HostState);
            Assert.Equal(size, (window.WindowWidth, window.WindowHeight));
        }

        MaximizeWin32(window);
        window.MoveToMonitor(monitor);
        Assert.Equal(framed, window.HostState);
        Assert.Equal(size, (window.WindowWidth, window.WindowHeight));
        Assert.Equal(WindowPlacement.CenterOn(window.Monitors[monitor], size.Width, size.Height), (window.WindowX, window.WindowY));

        MaximizeWin32(window);
        window.Resize(500, 340);
        Assert.Equal(framed, window.HostState);
        Assert.Equal((500, 340), (window.WindowWidth, window.WindowHeight));
        MaximizeWin32(window);
        window.MoveTo(120, 90);
        Assert.Equal(framed, window.HostState);
        Assert.Equal((120, 90, 500, 340), (window.WindowX, window.WindowY, window.WindowWidth, window.WindowHeight));
        MaximizeWin32(window);
        window.ApplyDisplay(window.CurrentDisplay);
        Assert.Equal(HostWindowState.Maximized, window.HostState.State);

        // Minimized from maximized, Windows brings the window back maximized.
        foreach (var mode in new[] { WindowMode.BorderlessFullscreen, WindowMode.ExclusiveFullscreen })
        {
            MaximizeWin32(window);
            ShowWindow(Win32Handle(window), 6);
            window.WindowMode = mode;
            Assert.Equal(HostWindowState.Minimized, window.HostState.State);
            ShowWindow(Win32Handle(window), 9);
            window.ServiceWindow();
            AssertCovers(window.Monitors[monitor], window);
            window.WindowMode = WindowMode.Windowed;
            Assert.Equal(framed, window.HostState);
            Assert.Equal((500, 340), (window.WindowWidth, window.WindowHeight));
        }
    }

    static void MaximizeWin32(AppWindow window)
    {
        ShowWindow(Win32Handle(window), 3);
        Assert.Equal(HostWindowState.Maximized, window.HostState.State);
    }

    // WS_CAPTION and WS_THICKFRAME. The taskbar stays above a window that covers its monitor with either one.
    const int CaptionAndSizingFrame = 0x00C00000 | 0x00040000;

    static int Win32Frame(AppWindow window) => GetWindowLongW(Win32Handle(window), -16) & CaptionAndSizingFrame;

    static unsafe nint Win32Handle(AppWindow window)
    {
        khaoz_platform_native_handles handles;
        KhaozNative.khaoz_platform_window_native_handles((khaoz_platform_window*)window.NativeWindowForTests, &handles);
        return (nint)handles.window;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern int ShowWindow(nint window, int command);

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern int GetWindowLongW(nint window, int index);
}
