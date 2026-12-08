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

public sealed partial class AppWindowDisposalTests
{
    [NativeFact]
    [Trait("Issue", "2151")]
    public Task Native_disposal_retries_the_drain_before_releasing_window_resources() => Run("disposal-drain-retry");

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

    [NativeFact]
    [Trait("Issue", "2151")]
    public Task GameApp_retries_the_drain_before_releasing_game_resources() => Run("game-disposal-drain-retry");

    internal static void ReplayGameDrainRetry()
    {
        const string title = "GameApp GPU drain replay";
        var device = new CloseDrainDevice();
        var window = CreateWindow(title, device);
        var options = GameAppOptions.For(title, 160, 120);
        options.WindowFactory = _ => window;
        options.DisableDiagnosticsOverlay = true;
        options.SuppressCrashReportFile = true;
        options.SuppressParentConsoleAttach = true;
        var game = new CloseDrainGame(options);
        uint id = Window(title);
        var pipeline = Assert.IsType<FakeGpuResourceFactory>(device.Factory).Pipelines[0];

        Assert.Same(device.Pending, Record.Exception(game.Dispose));
        Assert.False(game.ResourcesReleased);
        Assert.False(pipeline.Disposed);
        Assert.Equal(id, FindWindow(title));
        Assert.Equal(0, IsVisible(id));

        device.CanDrain = true;
        game.Dispose();
        Assert.True(game.ResourcesReleased);
        Assert.True(pipeline.Disposed);
        Assert.Equal(0u, FindWindow(title));
    }

    sealed class CloseDrainGame(in GameAppOptions options) : GameApp(options)
    {
        internal bool ResourcesReleased { get; private set; }
        protected override void OnDispose() => ResourcesReleased = true;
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
        internal VulkanResultException Pending { get; } = new(VulkanResultRefusal.PresentationCloseInconclusive,
            "Injected completion wait failure");
        public override IGpuFramebuffer SwapchainFramebuffer { get; } = new FakeFramebuffer(
            new GpuOutputDescription(null, [GpuPixelFormat.R8G8B8A8UNorm]), 160, 120);

        void IGpuCloseDrain.DrainForClose()
        {
            if (!CanDrain) throw Pending;
            _drained = true;
        }
    }
}
