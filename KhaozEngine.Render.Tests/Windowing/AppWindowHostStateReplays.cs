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

        window.WindowMode = WindowMode.ExclusiveFullscreen;
        Assert.Equal((HostWindowState.Fullscreen, WindowBorderTarget.Hidden), window.HostState);
        window.WindowMode = WindowMode.Windowed;
        Assert.Equal(framed, window.HostState);

        if (OperatingSystem.IsWindows()) ReplayWin32States(window);
        else
        {
            uint id = Window("host state replay");
            Fullscreen(id, true);
            Assert.Equal(WindowMode.Windowed, window.WindowMode);
            Assert.Equal(HostWindowState.Fullscreen, window.HostState.State);
            Fullscreen(id, false);
            Minimized(id, true);
            Assert.Equal(HostWindowState.Minimized, window.HostState.State);
        }
    }

    static unsafe void ReplayWin32States(AppWindow window)
    {
        khaoz_platform_native_handles handles;
        KhaozNative.khaoz_platform_window_native_handles((khaoz_platform_window*)window.NativeWindowForTests, &handles);
        foreach (var (command, state) in new[]
        {
            (3, HostWindowState.Maximized), (9, HostWindowState.Normal), (6, HostWindowState.Minimized), (9, HostWindowState.Normal),
        })
        {
            ShowWindow((nint)handles.window, command);
            Assert.Equal(state, window.HostState.State);
            if (state != HostWindowState.Minimized) Assert.Equal(WindowBorderTarget.Resizable, window.HostState.Border);
        }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern int ShowWindow(nint window, int command);
}
