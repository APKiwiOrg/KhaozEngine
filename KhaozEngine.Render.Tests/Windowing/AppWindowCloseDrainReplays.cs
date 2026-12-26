using System;
using System.Threading.Tasks;
using KhaozEngine.Game;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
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
}

public sealed partial class AppWindowDisposalTests
{
    internal static void ReplayNativeDrainRetry()
    {
        const string title = "GPU drain replay";
        bool canClose = false;
        var presentationPending = new VulkanResultException(VulkanResultRefusal.PresentationCloseInconclusive,
            "Injected presentation wait failure");
        var device = new CloseDrainDevice { OnDispose = () => { if (!canClose) throw presentationPending; } };
        var window = CreateWindow(title, device);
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
            "Injected presentation wait failure");
        bool canClose = false;
        var device = new CloseDrainDevice
        {
            CanDrain = true,
            OnDrain = () => throw drainFailure,
            OnDispose = () => { if (!canClose) throw presentationPending; },
        };
        var window = CreateWindow(title, device);
        var game = CreateCloseDrainGame(title, window, cleanupFailure);

        Assert.Same(presentationPending, Record.Exception(game.Dispose));
        Assert.True(game.ResourcesReleased);
        Window(title);

        canClose = true;
        Assert.Same(drainFailure, Record.Exception(game.Dispose));
        Assert.Equal(0u, FindWindow(title));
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
            "Injected completion wait failure");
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
