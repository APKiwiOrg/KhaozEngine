using System;
using System.Threading.Tasks;
using KhaozEngine.Game;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Native.Interop;
using KhaozEngine.Platform;
using KhaozEngine.Tests.Gpu;
using KhaozEngine.Tests.Native;
using KhaozEngine.Windowing;
using Xunit;
using static KhaozEngine.Tests.Windowing.PlatformReplayProcess;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class AppWindowReplayTests
{
    [NativeFact]
    [Trait("Issue", "2151")]
    public Task Native_disposal_retries_the_drain_before_releasing_window_resources() => Run("disposal-drain-retry");

    [NativeTheory]
    [InlineData("game-disposal-drain-retry")]
    [InlineData("game-disposal-drain-reentry")]
    [Trait("Issue", "2151")]
    public Task GameApp_keeps_resources_until_the_window_drain_finishes(string scenario) => Run(scenario);

    [NativeFact]
    [Trait("Issue", "2151")]
    public Task GameApp_reports_the_terminal_drain_failure_after_the_window_closes() => Run("game-disposal-drain-failure");

    [NativeTheory]
    [InlineData("disposal-late-window")]
    [InlineData("disposal-late-game")]
    [InlineData("disposal-late-startup")]
    [InlineData("disposal-never")]
    [Trait("Issue", "2357")]
    public Task Disposal_waits_for_a_late_gpu_and_gives_up_on_one_that_never_finishes(string scenario) => Run(scenario);
}

public sealed partial class AppWindowDisposalTests
{
    internal static void ReplayNativeDrainRetry()
    {
        const string title = "GPU drain replay";
        bool canClose = false;
        var presentationPending = new VulkanResultException(VulkanResultRefusal.PresentationCloseInconclusive,
            "Injected presentation wait failure") { CloseRefusal = GpuCloseRefusal.WorkPending };
        var device = new CloseDrainDevice { OnDispose = () => { if (!canClose) throw presentationPending; } };
        var window = CreateWindow(title, device);
        window.CloseRetry = OneAttempt;
        uint id = Window(title);
        window.RegisterClipboardProvider(() => title, _ => true);
        window.Run(frame =>
        {
            Assert.False(frame.RenderSuppressed);
            window.Close();
        });
        Assert.Equal(1, IsVisible(id));

        Assert.Same(device.Pending, Record.Exception(window.Dispose));
        Assert.Equal(id, FindWindow(title));
        Assert.Equal(0, IsVisible(id));
        Assert.Equal((true, title), ClipboardInterop.ReadRegisteredText());

        device.CanDrain = true;
        Assert.Same(presentationPending, Record.Exception(window.Dispose));
        Assert.False(ClipboardInterop.ReadRegisteredText().Produced);

        device.CanDrain = false;
        canClose = true;
        window.Dispose();
        Assert.Equal(0u, FindWindow(title));
        Assert.Equal(0u, Initialized());
    }

    internal static void ReplayGameDrainRetry(bool directWindowClose)
    {
        const string title = "GameApp GPU drain replay";
        var device = new CloseDrainDevice();
        var window = CreateWindow(title, device);
        window.CloseRetry = OneAttempt;
        var game = CreateCloseDrainGame(title, window);
        uint id = Window(title);
        var pipeline = Assert.IsType<FakeGpuResourceFactory>(device.Factory).Pipelines[0];
        Exception? reentryFailure = null;
        if (directWindowClose)
        {
            device.OnDrain = () =>
            {
                window.Dispose();
                reentryFailure = Record.Exception(game.Dispose);
            };
        }

        Assert.Same(device.Pending, Record.Exception(directWindowClose ? window.Dispose : game.Dispose));
        Assert.False(game.ResourcesReleased);
        Assert.False(pipeline.Disposed);
        Assert.Equal(id, FindWindow(title));
        Assert.Equal(0, IsVisible(id));
        if (directWindowClose) Assert.IsType<InvalidOperationException>(reentryFailure);

        device.CanDrain = true;
        device.OnDrain = null;
        if (directWindowClose) window.Dispose();
        game.Dispose();
        Assert.True(game.ResourcesReleased);
        Assert.True(pipeline.Disposed);
        Assert.Equal(0u, FindWindow(title));
    }

    internal static void ReplayGameDrainFailure()
    {
        const string title = "GameApp terminal drain replay";
        var drainFailure = new InvalidOperationException();
        var cleanupFailure = new InvalidOperationException();
        var presentationPending = new VulkanResultException(VulkanResultRefusal.PresentationCloseInconclusive,
            "Injected presentation wait failure") { CloseRefusal = GpuCloseRefusal.WorkPending };
        bool canClose = false;
        var device = new CloseDrainDevice
        {
            CanDrain = true,
            OnDrain = () => throw drainFailure,
            OnDispose = () => { if (!canClose) throw presentationPending; },
        };
        var window = CreateWindow(title, device);
        window.CloseRetry = OneAttempt;
        var game = CreateCloseDrainGame(title, window, cleanupFailure);

        Assert.Same(presentationPending, Record.Exception(game.Dispose));
        Assert.True(game.ResourcesReleased);
        Window(title);

        canClose = true;
        Assert.Same(drainFailure, Record.Exception(game.Dispose));
        Assert.Equal(0u, FindWindow(title));
    }

    internal static void ReplayLateClose(bool game)
    {
        const string title = "late GPU replay";
        var failure = new InvalidOperationException();
        bool closed = false;
        int waits = 0;
        LateGpu? drain = null, close = null;
        var device = new CloseDrainDevice
        {
            CanDrain = true,
            OnDrain = () => drain!.Answer(),
            OnDispose = () => { close!.Answer(); closed = true; },
        };
        var window = CreateWindow(title, device);
        window.CloseRetry = new() { Clock = static () => 0, Pause = _ => waits++ };
        var app = game ? CreateCloseDrainGame(title, window) : null;
        window.Show();
        (drain, close) = (new(window, title), new(window, title));

        Action play = () =>
        {
            using IDisposable owner = game ? app! : window;
            throw failure;
        };

        Assert.Same(failure, Record.Exception(play));
        Assert.Equal(2, waits);
        Assert.True(closed);
        if (game) Assert.True(app!.ResourcesReleased);
        Assert.Equal(0u, FindWindow(title));
        Assert.Equal(0u, Initialized());
    }

    internal static void ReplayLateCloseOfAFailedStart()
    {
        BindFixture();
        var failure = new InvalidOperationException();
        var device = new CloseDrainDevice();
        device.OnDrain = () => device.CanDrain = true;
        Assert.IsType<FakeGpuResourceFactory>(device.Factory).OnCreateCommandList = () => throw failure;

        Assert.Same(failure, Record.Exception(() => CreateWindow(RefusedTitle, device)));
        VerifyNoWindowSurvives();
        Assert.Equal((0, 0), AppWindow.PrimaryScreenSize());
    }

    internal static void ReplayCloseThatNeverFinishes()
    {
        const string title = "stuck GPU replay";
        long now = 0;
        var device = new CloseDrainDevice();
        var window = CreateWindow(title, device);
        var retry = window.CloseRetry = new() { Clock = () => now, Pause = pause => now += pause };
        window.Show();
        uint id = Window(title);

        Assert.Same(device.Pending, Record.Exception(window.Dispose));
        Assert.InRange(now, 1, retry.LimitMilliseconds);
        Assert.Equal(id, FindWindow(title));
        Assert.Equal(0, IsVisible(id));

        device.CanDrain = true;
        window.Dispose();
        Assert.Equal(0u, Initialized());
    }

    static GpuCloseRetry OneAttempt => new() { LimitMilliseconds = 0 };

    /// <summary>Work that ends once the window's events were processed after the first refusal.</summary>
    sealed class LateGpu(AppWindow window, string title)
    {
        bool _asked;

        internal void Answer()
        {
            uint id = Window(title);
            window.Dispose();
            Assert.Equal(id, FindWindow(title));
            if (_asked && PendingInput() > 0)
            {
                Assert.Equal(0, IsVisible(id));
                return;
            }
            Assert.False(_asked);
            _asked = true;
            Pointer(id, 3, 4);
            throw new VulkanResultException(VulkanResultRefusal.PresentationCloseInconclusive, "Injected late answer")
            { CloseRefusal = GpuCloseRefusal.WorkPending };
        }

        unsafe uint PendingInput()
        {
            var request = new khaoz_platform_poll_request
            {
                size = (uint)sizeof(khaoz_platform_poll_request),
                version = KhaozNative.KHAOZ_PLATFORM_RECORD_VERSION,
            };
            khaoz_platform_poll_result batch;
            KhaozNative.khaoz_platform_window_poll((khaoz_platform_window*)window.NativeWindowForTests, &request, &batch);
            return batch.event_count;
        }
    }

    static CloseDrainGame CreateCloseDrainGame(string title, AppWindow window, Exception? cleanupFailure = null)
    {
        var options = GameAppOptions.For(title, 160, 120);
        options.WindowFactory = _ => window;
        options.DisableDiagnosticsOverlay = true;
        options.SuppressCrashReportFile = true;
        options.SuppressParentConsoleAttach = true;
        return new CloseDrainGame(options, cleanupFailure);
    }

    sealed class CloseDrainGame(in GameAppOptions options, Exception? cleanupFailure) : GameApp(options)
    {
        internal bool ResourcesReleased { get; private set; }
        protected override void OnDispose()
        {
            ResourcesReleased = true;
            if (cleanupFailure is not null) throw cleanupFailure;
        }
    }

    sealed class CloseDrainDevice : FakeGpuDevice, IGpuCloseDrain
    {
        internal CloseDrainDevice() : base(GpuBackendKind.VulkanNative)
        {
            OnWaitForIdle = () =>
            {
                if (!_drained) throw new InvalidOperationException("An unbounded wait reached a pending GPU submission.");
            };
        }

        bool _drained;
        internal bool CanDrain { get; set; }
        internal Action? OnDrain { get; set; }
        internal VulkanResultException Pending { get; } = new(VulkanResultRefusal.PresentationCloseInconclusive,
            "Injected completion wait failure") { CloseRefusal = GpuCloseRefusal.WorkPending };
        public override IGpuFramebuffer SwapchainFramebuffer { get; } = new FakeFramebuffer(
            new GpuOutputDescription(null, [GpuPixelFormat.R8G8B8A8UNorm]), 160, 120);

        void IGpuCloseDrain.DrainForClose()
        {
            _drained = CanDrain;
            OnDrain?.Invoke();
            if (!_drained) throw Pending;
        }
    }
}
