using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using KhaozEngine.Diagnostics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Probes.WindowSystem;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowDisposalTests(ITestOutputHelper output)
{
    const int FramesPerStep = 3;
    const int PresentShown = 0;

    // An occluded present succeeds and shows nothing, so a step waits this long for one that did show.
    static readonly TimeSpan ShownWithin = TimeSpan.FromSeconds(5);

    [WindowsNativeFact]
    public async Task Direct3D11_follows_an_SDL_window_through_its_life() =>
        output.WriteLine(await Run("d3d11-life", "windows", fixture: false, backendPin: "d3d11-native"));

    // Compared as one value, so a failure prints the step and everything it showed.
    readonly record struct WindowStep(string Name, bool Suppressed, (int Width, int Height) Client,
        (int Width, int Height) Frame, (int Width, int Height) Swapchain, long Presents);

    [SupportedOSPlatform("windows")]
    internal static void ReplayDirect3D11Life()
    {
        using var window = new AppWindow("Direct3D 11 life", 320, 240) { BackgroundThrottle = BackgroundThrottlePolicy.Disabled };
        var device = Assert.IsType<D3D11GpuDevice>(window.GpuDevice);
        Assert.Equal("sdl", PlatformWindow.Host(window));
        // run-managed-tests.py prints this line for a run that passes. A failure shows only the error stream.
        string adapter = $"Direct3D 11 adapter: {window.AdapterDescription}";
        Console.WriteLine(adapter);
        Console.Error.WriteLine(adapter);
        nint handle = Win32Handle(window);
        var display = window.Monitors[window.CurrentMonitorIndex];
        var covered = (display.Width, display.Height);
        var resized = (Width: 480, Height: 320);
        (string Name, Action Enter, (int Width, int Height)? Shows)[] life =
        [
            ("show", () => { }, (320, 240)),
            ("resize", () => window.Resize(resized.Width, resized.Height), resized),
            ("borderless", () => window.WindowMode = WindowMode.BorderlessFullscreen, covered),
            ("windowed after borderless", () => window.WindowMode = WindowMode.Windowed, resized),
            ("exclusive", () => window.WindowMode = WindowMode.ExclusiveFullscreen, covered),
            ("windowed after exclusive", () => window.WindowMode = WindowMode.Windowed, resized),
            ("minimize", () => ShowWindow(handle, 6), null),
            ("restore", () => ShowWindow(handle, 9), resized),
        ];

        int step = 0;
        int frames = 0;
        long presented = 0;
        var presents = new List<string>();
        var clock = new Stopwatch();
        window.Run(frame =>
        {
            if (++frames == 1)
            {
                presented = window.Counters.FramesBegun;
                presents.Clear();
                clock.Restart();
                return;
            }

            var (name, _, shows) = life[step];
            int? result = device.LastPresentResultForTests;
            if (!presents.Contains($"0x{result:X8}")) presents.Add($"0x{result:X8}");
            if (frames <= FramesPerStep) return;

            // A new size reaches the swapchain after the next frame's present, so a step is read once it has settled.
            if (frames == FramesPerStep + 1)
            {
                var target = device.SwapchainFramebuffer!;
                Assert.Equal(
                    shows is { } size
                        ? new WindowStep(name, false, size, size, size, FramesPerStep)
                        : new WindowStep(name, true, (0, 0), (0, 0), resized, 0),
                    new WindowStep(name, frame.RenderSuppressed, ClientSize(handle), (frame.Width, frame.Height),
                        ((int)target.Width, (int)target.Height), window.Counters.FramesBegun - presented));
            }

            if (shows is not null && result != PresentShown)
            {
                Assert.True(clock.Elapsed < ShownWithin,
                    $"No present was shown in the step '{name}'. The results were {string.Join(", ", presents)}.");
                return;
            }

            if (++step == life.Length)
            {
                window.Close();
                return;
            }
            life[step].Enter();
            frames = 0;
        });
        Assert.Equal(life.Length, step);
        Assert.Null(device.Diagnostics.DeviceLossReason);
        CloseDirect3D11(window, device, handle);
    }

    [SupportedOSPlatform("windows")]
    static void CloseDirect3D11(AppWindow window, D3D11GpuDevice device, nint handle)
    {
        // The device only logs a teardown step that fails.
        var log = new InMemorySink();
        var options = new LoggerOptions { MinimumLevel = LogLevel.Warn, Synchronous = true };
        options.Sinks.Add(log);
        using var manager = new LogManager(options);
        using var logging = Log.Use(manager);

        bool? deviceClosedFirst = null;
        HookProcedure hook = (code, destroyed, data) =>
        {
            if (code == DestroysWindow && destroyed == handle)
                deviceClosedFirst = device.ReadMemorySnapshot().LiveResourceCount.Status == GpuDiagnosticStatus.Invalid;
            return CallNextHookEx(0, code, destroyed, data);
        };
        nint installed = SetWindowsHookExW(ThreadWindowHook, hook, 0, GetCurrentThreadId());
        Assert.NotEqual(0, installed);
        try { window.Dispose(); }
        finally { UnhookWindowsHookEx(installed); }
        GC.KeepAlive(hook);

        Assert.True(deviceClosedFirst);
        Assert.True(window.IsDisposed);
        Assert.Equal(0, IsWindow(handle));
        Assert.Empty(log.Entries.Select(entry => entry.Message));
    }

    static unsafe (int Width, int Height) ClientSize(nint window)
    {
        int* client = stackalloc int[4];
        Assert.NotEqual(0, GetClientRect(window, client));
        return (client[2], client[3]);
    }

    // WH_CBT, and the HCBT_DESTROYWND it reports before a window goes.
    const int ThreadWindowHook = 5;
    const int DestroysWindow = 4;

    delegate nint HookProcedure(int code, nint window, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern nint SetWindowsHookExW(int kind, HookProcedure procedure, nint module, uint thread);

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern int UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern nint CallNextHookEx(nint hook, int code, nint window, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern unsafe int GetClientRect(nint window, int* client);

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern int IsWindow(nint window);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern uint GetCurrentThreadId();
}
