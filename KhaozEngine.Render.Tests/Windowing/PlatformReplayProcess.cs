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

internal enum FullscreenReply
{
    Decline, Accept, Timeout, Disconnect, EnterDuringResize, StallEntry, TimeoutExit, StallExit, RefuseBeforeSync,
}

internal enum WindowManagerReply { Answers, AnswersLate, IgnoresMinimize, ReturnsMaximized }

internal static class PlatformReplayProcess
{
    internal static Task<string> Run(string scenario, string driver = "offscreen", bool fixture = true, string? backendPin = null,
        string? usableBounds = null)
    {
        var environment = ReplayEnvironment(driver);
        environment["SDL_DISPLAY_USABLE_BOUNDS"] = usableBounds;
        if (backendPin is not null) environment[GpuBackendSelector.EnvVarName] = backendPin;
        return NativeTestProcess.Run(typeof(PlatformReplayProcess).Assembly, environment,
            fixture ? FixturePath("khaoz_native_platform_fixture") : null, "window-platform", scenario);
    }

    internal static Task<string> RunOnStockHost(string scenario, string? library) =>
        NativeTestProcess.RunWithNativeAsset(typeof(PlatformReplayProcess).Assembly, ReplayEnvironment("offscreen", provider: null),
            library is null ? null : FixturePath(library), "window-platform", scenario);

    static Dictionary<string, string?> ReplayEnvironment(string driver, string? provider = "native") => new()
    {
        ["KE_WINDOW_PROVIDER"] = provider,
        ["SDL_VIDEO_DRIVER"] = driver,
        ["KE_WINDOW_MONITOR"] = null,
        ["KE_WINDOW_FOCUS"] = "0",
        ["KE_MAX_FRAMES"] = null,
    };

    static string FixturePath(string library) =>
        Path.Combine(AppContext.BaseDirectory, "PlatformTestAssets", NativeTestProcess.LibraryFile(library));

    internal static int MainScenario(string scenario)
    {
        switch (scenario)
        {
            case "focus": InputAccumulatorTests.ReplayNativeFocus(); break;
            case "gestures": InputAccumulatorTests.ReplayNativeGestures(); break;
            case "buffers": InputAccumulatorTests.ReplayNativeBuffers(); break;
            case "capture": InputAccumulatorPointsTests.ReplayNativeCapture(); break;
            case "capture-unsupported": InputAccumulatorPointsTests.ReplayNativeCaptureUnavailable(); break;
            case "gamepad": GamepadStateTests.ReplayNativeReconnect(); break;
            case "fullscreen-windowed": AppWindowDisposalTests.ReplayNativeFullscreen(WindowMode.Windowed); break;
            case "fullscreen-borderless": AppWindowDisposalTests.ReplayNativeFullscreen(WindowMode.BorderlessFullscreen); break;
            case "fullscreen-stale-bounds": AppWindowDisposalTests.ReplayNativeFullscreen(WindowMode.Windowed, resizeBeforeEntry: true); break;
            case "fullscreen-size-only": AppWindowDisposalTests.ReplayNativeFullscreen(WindowMode.Windowed, overridePosition: false); break;
            case "fullscreen-position-only": AppWindowDisposalTests.ReplayNativeFullscreen(WindowMode.Windowed, overrideSize: false); break;
            case "fullscreen-hidden-engine": AppWindowDisposalTests.ReplayDeferredEngineFullscreen(accepted: true); break;
            case "fullscreen-declined-engine": AppWindowDisposalTests.ReplayDeferredEngineFullscreen(accepted: false); break;
            case "fullscreen-visible-refusal": AppWindowDisposalTests.ReplayFullscreenFailure(FullscreenReply.Decline, false); break;
            case "fullscreen-hidden-timeout": AppWindowDisposalTests.ReplayFullscreenFailure(FullscreenReply.Timeout, true); break;
            case "fullscreen-visible-disconnect": AppWindowDisposalTests.ReplayFullscreenFailure(FullscreenReply.Disconnect, false); break;
            case "fullscreen-late": AppWindowDisposalTests.ReplayFullscreenFailure(FullscreenReply.Timeout, true, late: true); break;
            case "fullscreen-rollback-enter": AppWindowDisposalTests.ReplayRollbackEnter(); break;
            case "fullscreen-superseded": AppWindowDisposalTests.ReplayCancelledRequest(entering: true, confirmed: false); break;
            case "fullscreen-cancelled": AppWindowDisposalTests.ReplayCancelledRequest(entering: true, confirmed: true); break;
            case "fullscreen-superseded-exit": AppWindowDisposalTests.ReplayCancelledRequest(entering: false, confirmed: false); break;
            case "fullscreen-cancelled-exit": AppWindowDisposalTests.ReplayCancelledRequest(entering: false, confirmed: true); break;
            case "fullscreen-refused-repeat": AppWindowDisposalTests.ReplayRefusedFullscreenRepeat(); break;
            case "fullscreen-refused-display": AppWindowDisposalTests.ReplayRefusedDisplay(); break;
            case "fullscreen-reentry": AppWindowDisposalTests.ReplayReentrantControl(); break;
            case "fullscreen-engine": AppWindowDisposalTests.ReplayEngineFullscreen(); break;
            case "host-state": AppWindowDisposalTests.ReplayHostState(); break;
            case "restore-monitor":
            case "restore-borderless":
            case "restore-unanswered":
            case "restore-minimize":
            case "restore-activation":
            case "restore-ignored-minimize":
            case "restore-returns-maximized":
            case "restore-wayland": AppWindowDisposalTests.ReplayRestore(scenario); break;
            case "disposal": AppWindowDisposalTests.ReplayNativeDisposal(); break;
            case "disposal-close-retry": AppWindowDisposalTests.ReplayNativeGpuClose(inconclusive: true); break;
            case "disposal-close-failure": AppWindowDisposalTests.ReplayNativeGpuClose(inconclusive: false); break;
            case "disposal-window-leased": AppWindowDisposalTests.ReplayNativeLeasedDestroy(vulkan: false); break;
            case "disposal-window-leased-vulkan": AppWindowDisposalTests.ReplayNativeLeasedDestroy(vulkan: true); break;
            case "disposal-drain-retry": AppWindowDisposalTests.ReplayNativeDrainRetry(); break;
            case "game-disposal-drain-retry": AppWindowDisposalTests.ReplayGameDrainRetry(directWindowClose: false); break;
            case "game-disposal-drain-reentry": AppWindowDisposalTests.ReplayGameDrainRetry(directWindowClose: true); break;
            case "game-disposal-drain-failure": AppWindowDisposalTests.ReplayGameDrainFailure(); break;
            case "disposal-late-window": AppWindowDisposalTests.ReplayLateClose(game: false); break;
            case "disposal-late-game": AppWindowDisposalTests.ReplayLateClose(game: true); break;
            case "disposal-late-startup": AppWindowDisposalTests.ReplayLateCloseOfAFailedStart(); break;
            case "disposal-never": AppWindowDisposalTests.ReplayCloseThatNeverFinishes(); break;
            case "disposal-from-prepare": AppWindowDisposalTests.ReplayNativeFrameDisposal("prepare"); break;
            case "disposal-from-record": AppWindowDisposalTests.ReplayNativeFrameDisposal("record"); break;
            case "disposal-from-filter": AppWindowDisposalTests.ReplayNativeFrameDisposal("filter"); break;
            case "clipboard": AppWindowDisposalTests.ReplayNativeClipboard(); break;
            case "drawable": AppWindowDisposalTests.ReplayNativeDrawable(); break;
            case "unshown-pace": AppWindowDisposalTests.ReplayUnshownPace(); break;
            case "scaled-place": AppWindowDisposalTests.ReplayScaledPlace(); break;
            case "shipping": AppWindowDisposalTests.ReplayNativeHandleRefusal(fixture: false); break;
            case "shipping-window-gone": AppWindowDisposalTests.ReplayNativeHandleRefusal(fixture: true); break;
            case "startup-unsupported-rid": AppWindowDisposalTests.ReplayUnsupportedRid(); break;
            case "startup-load-failed": AppWindowDisposalTests.ReplayStartupRefusal(NativeWindowBackendStatus.LoadFailed, null); break;
            case "startup-abi-mismatch": AppWindowDisposalTests.ReplayStartupRefusal(NativeWindowBackendStatus.AbiMismatch, NativeTestAbi.Stale); break;
            case "startup-missing-core-export":
            case "startup-missing-window-export": AppWindowDisposalTests.ReplayStartupRefusal(NativeWindowBackendStatus.MissingExport, NativeTestAbi.Current); break;
            case "startup-missing-metrics-export": AppWindowDisposalTests.ReplayMissingMetricsExport(); break;
            case "d3d11-life" when OperatingSystem.IsWindows(): AppWindowDisposalTests.ReplayDirect3D11Life(); break;
            case "vulkan-life" when OperatingSystem.IsWindows(): AppWindowDisposalTests.ReplayVulkanLife(); break;
            case "host-choice-window": AppWindowDisposalTests.ReplayHostChoice(scaled: false); break;
            case "host-choice-scaled": AppWindowDisposalTests.ReplayHostChoice(scaled: true); break;
            case "startup-provider-missing-export": AppWindowDisposalTests.ReplayProviderMissingExport(); break;
            case "message-box":
            case "message-box-without-desktop":
            case "message-box-without-library": SystemMessageBoxTests.Replay(scenario); break;
            case "qualification-handles": QualificationStartupTests.VerifyOffscreenHandleRefusal(); break;
            default:
                if (scenario.StartsWith("state-", StringComparison.Ordinal)) AppWindowDisposalTests.ReplayStateRequest(scenario);
                else if (scenario.StartsWith("place-", StringComparison.Ordinal)) AppWindowDisposalTests.ReplayPlacement(scenario);
                else if (scenario.StartsWith("bounds-", StringComparison.Ordinal)) AppWindowDisposalTests.ReplayWindowedBounds(scenario);
                else if (scenario.StartsWith("answer-", StringComparison.Ordinal)) AppWindowDisposalTests.ReplayAnswer(scenario);
                else throw new ArgumentOutOfRangeException(nameof(scenario));
                break;
        }
        return 0;
    }

    static long s_now;

    /// <summary>Runs turns of the window's loop. The replay's clock stands still between them.</summary>
    internal static void Turns(AppWindow window, int count, int milliseconds = 25)
    {
        for (int turn = 0; turn < count; turn++)
        {
            s_now += milliseconds;
            window.ServiceWindow();
        }
    }

    /// <summary>Runs the turns in which a window system has time to answer a request and the one that repeats it.</summary>
    internal static void Settle(AppWindow window) => Turns(window, 21);

    internal static AppWindow CreateWindow(string title, FakeGpuDevice? gpu = null, GpuWindowKind kind = default,
        int width = 64, int height = 48, (float Fraction, float MaxScale)? fit = null)
    {
        BindFixture();
        var window = AppWindow.CreateNativeReplayWindow(title, () =>
        {
            var device = gpu ?? new FakeGpuDevice();
            return new GpuDeviceContext(device, null, null,
                new GpuBackendSelection(device.Backend, GpuBackendSource.OsProbe, null), ownsDevice: true);
        }, kind, width, height, static () => s_now, fit);
        window.RendererInitializesSwapchain = true;
        window.BackgroundThrottle = BackgroundThrottlePolicy.Disabled;
        return window;
    }

    static bool s_bound;

    internal static void BindFixture()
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
    internal static void Maximize(uint window) => Assert.Equal(1, SetMaximized(window));
    internal static void FollowWindowManager(WindowManagerReply reply) => Assert.Equal(1, SetupWindowManager(reply));
    internal static void AnswerRequests(uint window) => Assert.Equal(1, AnswerWindowRequests(window));
    internal static void AnswerInTurns(bool takesSize = true, bool tellsFrame = true)
    {
        SetupFrame(tellsFrame ? 1 : 0);
        SetupTurns(takesSize ? 1 : 0);
    }

    internal static bool AnswerNext(uint window) => AnswerNextRequest(window) != 0;
    internal static void Lease(nint window, bool held) => Assert.Equal(1, SetLease(window, held ? 1 : 0));
    internal static void DeferFullscreenEntry(bool accepted) => Assert.Equal(1, SetDeferredFullscreenEntry(accepted ? FullscreenReply.Accept : FullscreenReply.Decline));
    internal static void RestoreCompositorBounds(uint window, int x, int y, int width, int height) =>
        Assert.Equal(1, SetCompositorBounds(new BoundsSample(window, x, y, width, height)));
    internal static void AddScaledDisplay(float scale) => Assert.Equal(1, SetupScaledDisplay(scale));
    internal static void RemoveDisplay(int index) => Assert.Equal(1, DetachDisplay(index));
    internal static void EnableFullscreenControls() => Assert.Equal(1, SetupFullscreenControls());
    internal static void Fullscreen(uint window, bool fullscreen) =>
        Assert.Equal(1, SetFullscreen(window, fullscreen ? 1 : 0));
    internal static void Focus(uint window) => Assert.Equal(1, SetFocus(window));
    internal static void KeyDown(uint window, ScanCode code, bool repeat = false) =>
        Assert.Equal(1, PostKey(new KeySample(window, code, repeat)));
    internal static void Text(uint window, bool committed) =>
        Assert.Equal(1, PostText(new TextSample(window, committed)));
    internal static void Pointer(uint window, float x, float y, float dx = 0, float dy = 0, bool button = false) =>
        Assert.Equal(1, PostPointer(new PointerSample(window, x, y, dx, dy, button)));
    internal static void Wheel(uint window, int copies = 1) =>
        Assert.Equal(copies, PostWheel(new WheelSample(window, copies)));
    internal static void SetPad(uint id, bool down, short leftY) =>
        Assert.Equal(1, WritePad(new PadSample(id, leftY, down)));
    internal static void DetachPad(uint id) => Assert.Equal(1, RemovePad(id));

    internal static void Gesture(in GestureSample sample) => Assert.Equal(1, PostGesture(sample));

    [StructLayout(LayoutKind.Sequential)]
    readonly struct BoundsSample(uint window, int x, int y, int width, int height)
    {
        public readonly uint Window = window;
        public readonly int X = x;
        public readonly int Y = y;
        public readonly int Width = width;
        public readonly int Height = height;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct GestureSample(uint window, PointerGestureSample sample)
    {
        public readonly uint Window = window;
        public readonly uint Kind = (uint)sample.Kind;
        public readonly uint Phase = (uint)sample.Phase;
        public readonly uint Momentum = sample.IsMomentum ? 1u : 0u;
        public readonly float Dx = sample.ScrollDelta.X;
        public readonly float Dy = sample.ScrollDelta.Y;
        public readonly float Scale = sample.ScaleFactor;
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly struct KeySample(uint window, ScanCode code, bool repeat)
    {
        public readonly uint Window = window;
        public readonly int ScanCode = (int)code;
        public readonly int Repeat = repeat ? 1 : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly struct TextSample(uint window, bool committed)
    {
        public readonly uint Window = window;
        public readonly int Committed = committed ? 1 : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly struct PointerSample(uint window, float x, float y, float dx, float dy, bool button)
    {
        public readonly uint Window = window;
        public readonly int Button = button ? 1 : 0;
        public readonly float X = x;
        public readonly float Y = y;
        public readonly float Dx = dx;
        public readonly float Dy = dy;
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly struct WheelSample(uint window, int copies)
    {
        public readonly uint Window = window;
        public readonly int Copies = copies;
    }

    [StructLayout(LayoutKind.Sequential)]
    readonly struct PadSample(uint id, short leftY, bool down)
    {
        public readonly uint Id = id;
        public readonly short LeftY = leftY;
        public readonly ushort Down = (ushort)(down ? 1 : 0);
    }

    const string Fixture = "khaoz_platform_replay";

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_gesture", CallingConvention = CallingConvention.Cdecl)]
    static extern int PostGesture(in GestureSample sample);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_initialized", CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint Initialized();

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_window", CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint FindWindow([MarshalAs(UnmanagedType.LPUTF8Str)] string title);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_visible", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int IsVisible(uint window);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_focus", CallingConvention = CallingConvention.Cdecl)]
    static extern int SetFocus(uint window);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_defer_fullscreen_entry", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int SetDeferredFullscreenEntry(FullscreenReply outcome);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void ControlCallback();

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_on_sync", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void OnSync(ControlCallback? callback);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_has_display_mode", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int HasDisplayMode(uint id);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_bordered", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int Bordered(uint id);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_restore_bounds", CallingConvention = CallingConvention.Cdecl)]
    static extern int SetCompositorBounds(in BoundsSample sample);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_enable_fullscreen_controls", CallingConvention = CallingConvention.Cdecl)]
    static extern int SetupFullscreenControls();

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_add_scaled_display", CallingConvention = CallingConvention.Cdecl)]
    static extern int SetupScaledDisplay(float scale);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_remove_display", CallingConvention = CallingConvention.Cdecl)]
    static extern int DetachDisplay(int index);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_refuse_moves", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void RefuseMoves();

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_refuse_restores", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void RefuseRestores();

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_report_exit_first", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void ReportExitFirst();

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_put_back_at_once", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void PutBackAtOnce();

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_enter_system_fullscreen", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void EnterSystemFullscreen(uint window);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_leave_system_fullscreen", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void LeaveSystemFullscreen(uint window);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_answer_in_turns", CallingConvention = CallingConvention.Cdecl)]
    static extern void SetupTurns(int takesSize);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_tells_frame", CallingConvention = CallingConvention.Cdecl)]
    static extern void SetupFrame(int tells);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_cut_height", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void CutHeight(int height);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_zoom_when_framed", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void ZoomWhenFramed();

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_answer_next", CallingConvention = CallingConvention.Cdecl)]
    static extern int AnswerNextRequest(uint window);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_hold_bounds", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void HoldBounds(uint window);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_hold_maximized", CallingConvention = CallingConvention.Cdecl)]
    internal static extern void HoldMaximized(uint window);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_fullscreen", CallingConvention = CallingConvention.Cdecl)]
    static extern int SetFullscreen(uint window, int fullscreen);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_minimized", CallingConvention = CallingConvention.Cdecl)]
    static extern int SetMinimized(uint window, int minimized);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_maximize", CallingConvention = CallingConvention.Cdecl)]
    static extern int SetMaximized(uint window);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_follow_window_manager", CallingConvention = CallingConvention.Cdecl)]
    static extern int SetupWindowManager(WindowManagerReply reply);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_answer_requests", CallingConvention = CallingConvention.Cdecl)]
    static extern int AnswerWindowRequests(uint window);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_focused", CallingConvention = CallingConvention.Cdecl)]
    internal static extern int IsFocused(uint window);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_lease", CallingConvention = CallingConvention.Cdecl)]
    static extern int SetLease(nint window, int held);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_key", CallingConvention = CallingConvention.Cdecl)]
    static extern int PostKey(in KeySample sample);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_text", CallingConvention = CallingConvention.Cdecl)]
    static extern int PostText(in TextSample sample);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_pointer", CallingConvention = CallingConvention.Cdecl)]
    static extern int PostPointer(in PointerSample sample);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_wheel", CallingConvention = CallingConvention.Cdecl)]
    static extern int PostWheel(in WheelSample sample);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_attach_pad", CallingConvention = CallingConvention.Cdecl)]
    internal static extern uint AttachPad();

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_set_pad", CallingConvention = CallingConvention.Cdecl)]
    static extern int WritePad(in PadSample sample);

    [DllImport(Fixture, EntryPoint = "ke_platform_fixture_detach_pad", CallingConvention = CallingConvention.Cdecl)]
    static extern int RemovePad(uint id);
}
