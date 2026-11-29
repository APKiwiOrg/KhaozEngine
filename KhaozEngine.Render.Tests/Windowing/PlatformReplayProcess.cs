using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

internal static class PlatformReplayProcess
{
    internal static Task<string> Run(string scenario, string driver = "offscreen", bool fixture = true) =>
        NativeTestProcess.Run(typeof(PlatformReplayProcess).Assembly,
            new Dictionary<string, string?>
            {
                ["KE_WINDOW_PROVIDER"] = "native",
                ["SDL_VIDEO_DRIVER"] = driver,
                ["KE_WINDOW_MONITOR"] = null,
                ["KE_WINDOW_FOCUS"] = "0",
                ["KE_MAX_FRAMES"] = null,
            },
            fixture ? Path.Combine(AppContext.BaseDirectory, "PlatformTestAssets",
                NativeTestProcess.LibraryFile("khaoz_native_platform_fixture")) : null,
            "window-platform", scenario);

    internal static int MainScenario(string scenario)
    {
        switch (scenario)
        {
            case "focus": InputAccumulatorTests.ReplayNativeFocus(); break;
            case "buffers": InputAccumulatorTests.ReplayNativeBuffers(); break;
            case "capture": InputAccumulatorPointsTests.ReplayNativeCapture(); break;
            case "capture-unsupported": InputAccumulatorPointsTests.ReplayNativeCaptureUnavailable(); break;
            case "gamepad": GamepadStateTests.ReplayNativeReconnect(); break;
            case "disposal": AppWindowDisposalTests.ReplayNativeDisposal(); break;
            case "drawable": AppWindowDisposalTests.ReplayNativeDrawable(); break;
            case "shipping": AppWindowDisposalTests.ReplayNativeHandleRefusal(); break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }
        return 0;
    }

    internal static AppWindow CreateWindow(string title, FakeGpuDevice? gpu = null)
    {
        BindFixture();
        var window = AppWindow.CreateNativeReplayWindow(title, () =>
        {
            var device = gpu ?? new FakeGpuDevice();
            return new GpuDeviceContext(device, null, null,
                new GpuBackendSelection(device.Backend, GpuBackendSource.OsProbe, null), ownsDevice: true);
        });
        window.RendererInitializesSwapchain = true;
        window.BackgroundThrottle = BackgroundThrottlePolicy.Disabled;
        return window;
    }

    static bool s_bound;

    static void BindFixture()
    {
        if (s_bound) return;
        NativeLibrary.SetDllImportResolver(typeof(PlatformReplayProcess).Assembly, (name, _, _) =>
            name == "khaoz_platform_replay"
                ? NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "runtimes",
                    RuntimeInformation.RuntimeIdentifier, "native", NativeTestProcess.LibraryFile("khaoz_native")))
                : 0);
        s_bound = true;
    }

    internal enum ScanCode
    {
        A = 4,
        B = 5,
        C = 6,
        KeypadEnter = 88,
    }

    internal static uint Window(string title)
    {
        uint id = FindWindow(title);
        Assert.NotEqual(0u, id);
        return id;
    }

    internal static void Minimized(uint window, bool minimized) => Assert.Equal(1, SetMinimized(window, minimized ? 1 : 0));
    internal static void Focus(uint window) => Assert.Equal(1, SetFocus(window));
    internal static void KeyDown(uint window, ScanCode code, bool repeat = false) =>
        Assert.Equal(1, PostKey(window, (int)code, repeat ? 1 : 0));
    internal static void Text(uint window, bool committed) => Assert.Equal(1, PostText(window, committed ? 1 : 0));
    internal static void Pointer(uint window, float x, float y, float dx = 0, float dy = 0, bool button = false) =>
        Assert.Equal(1, PostPointer(window, button ? 1 : 0, x, y, dx, dy));
    internal static void Wheel(uint window, int copies = 1) => Assert.Equal(copies, PostWheel(window, copies));
    internal static void SetPad(uint id, bool down, short leftY) => Assert.Equal(1, WritePad(id, down ? 1 : 0, leftY));
    internal static void DetachPad(uint id) => Assert.Equal(1, RemovePad(id));

    const string Fixture = "khaoz_platform_replay";

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_initialized", CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint Initialized();

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_window", CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint FindWindow([MarshalAs(UnmanagedType.LPUTF8Str)] string title);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_focus", CallingConvention = CallingConvention.Cdecl)]
    static extern int SetFocus(uint window);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_minimized", CallingConvention = CallingConvention.Cdecl)]
    static extern int SetMinimized(uint window, int minimized);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_key", CallingConvention = CallingConvention.Cdecl)]
    static extern int PostKey(uint window, int code, int repeat);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_text", CallingConvention = CallingConvention.Cdecl)]
    static extern int PostText(uint window, int sample);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_pointer", CallingConvention = CallingConvention.Cdecl)]
    static extern int PostPointer(uint window, int button, float x, float y, float dx, float dy);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_wheel", CallingConvention = CallingConvention.Cdecl)]
    static extern int PostWheel(uint window, int copies);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_attach_pad", CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint AttachPad();

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_set_pad", CallingConvention = CallingConvention.Cdecl)]
    static extern int WritePad(uint id, int down, short leftY);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_detach_pad", CallingConvention = CallingConvention.Cdecl)]
    static extern int RemovePad(uint id);
}
