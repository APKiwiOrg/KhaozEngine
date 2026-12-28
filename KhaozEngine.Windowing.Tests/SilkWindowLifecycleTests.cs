using System;
using System.Reflection;
using System.Threading;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Windowing;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

public sealed partial class SilkWindowLifecycleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrameFailureSurfacesFromRunAndLeavesTheBorrowedWindowDisposable(bool refreshDuringEvents)
    {
        var host = new Host { RenderOneFrame = true, RefreshDuringEvents = refreshDuringEvents };
        var window = host.Open();
        window.RendererInitializesSwapchain = true;
        var failure = new InvalidOperationException();

        var thrown = Assert.Throws<InvalidOperationException>(() => window.Run(ThrowFrameFailure));
        Assert.Same(failure, thrown);
        Assert.Contains(nameof(ThrowFrameFailure), thrown.StackTrace);
        Assert.True(window.Exists);
        Assert.True(host.Alive);

        window.Dispose();
        Assert.True(host.GpuClosedWhileWindowAlive);
        Assert.False(host.Alive);
        if (refreshDuringEvents) Assert.True(host.RefreshReturned);

        void ThrowFrameFailure(Frame frame) => throw failure;
    }

    [Theory]
    [InlineData(GpuBackendKind.VulkanNative, false)]
    [InlineData(GpuBackendKind.MetalNative, false)]
    [InlineData(GpuBackendKind.MetalNative, true)]
    public void InconclusiveGpuCloseKeepsTheBorrowedWindowForRetry(GpuBackendKind backend, bool hideFails)
    {
        Exception failure = backend == GpuBackendKind.VulkanNative
            ? new VulkanResultException(VulkanResultRefusal.PresentationCloseInconclusive, "Injected close result")
              { Call = "vkWaitForFences (present)", ResultCode = -1 }
            : new PendingCloseException();
        var host = new Host { Backend = backend, GpuCloseFailure = failure, HideFails = hideFails };
        var window = host.Open();
        window.Run(_ => throw new InvalidOperationException());
        Assert.True(host.Visible);

        Assert.Same(failure, Record.Exception(window.Dispose));
        Assert.True(host.Alive);
        Assert.True(host.GpuHoldsWindow);
        Assert.Equal(hideFails, host.Visible);
        Assert.True(host.GpuClosedWhileWindowAlive);
        Assert.Equal(backend, window.BackendSelection.Backend);

        host.GpuCloseFailure = null;
        window.Dispose();
        Assert.False(host.GpuHoldsWindow);
        Assert.False(host.Alive);

        window.Dispose();
        Assert.True(host.GpuClosedWhileWindowAlive);
    }

    [Fact]
    [Trait("Issue", "2151")]
    public void InconclusiveDrainKeepsTheSilkWindowAndItsResourcesForRetry()
    {
        var pending = new PendingCloseException();
        var host = new Host { RenderOneFrame = true, ResizeWhileHiding = true, DrainFailure = pending };
        var window = host.Open();
        window.RendererInitializesSwapchain = true;
        window.BackgroundThrottle = BackgroundThrottlePolicy.Disabled;
        window.Run(frame =>
        {
            Assert.False(frame.RenderSuppressed);
            window.Close();
        });

        var drawable = host.Drawable;
        var thrown = Assert.Throws<PendingCloseException>(window.Dispose);
        Assert.Same(pending, thrown);
        Assert.Contains(nameof(IGpuCloseDrain.DrainForClose), thrown.StackTrace);
        Assert.True(host.Alive);
        Assert.False(host.Visible);
        Assert.True(host.InputAlive);
        Assert.True(host.CommandsAlive);
        Assert.True(host.GpuHoldsWindow);
        Assert.Equal(drawable, host.Drawable);

        host.CanDrain = true;
        window.Dispose();
        Assert.False(host.InputAlive);
        Assert.False(host.CommandsAlive);
        Assert.False(host.GpuHoldsWindow);
        Assert.False(host.Alive);
    }

    [Fact]
    [Trait("Issue", "2151")]
    public void TerminalDrainFailureSurfacesAfterTheSilkWindowIsDestroyed()
    {
        var failure = new InvalidOperationException();
        var host = new Host { DrainFailure = failure };
        var window = host.Open();

        Assert.Same(failure, Record.Exception(window.Dispose));
        Assert.False(host.InputAlive);
        Assert.False(host.CommandsAlive);
        Assert.False(host.GpuHoldsWindow);
        Assert.False(host.Alive);
    }

    [Fact]
    public void FailedSilkDestroyCanBeRetriedAfterGpuClose()
    {
        var failure = new InvalidOperationException();
        var host = new Host { WindowDestroyFailure = failure };
        var window = host.Open();

        Assert.Same(failure, Record.Exception(window.Dispose));
        Assert.True(host.Alive);
        Assert.False(host.GpuHoldsWindow);

        host.WindowDestroyFailure = null;
        window.Dispose();
        Assert.False(host.Alive);
    }

    [Fact]
    public void SilkDisposeRefusesForeignThreadsBeforeTeardown()
    {
        var host = new Host();
        var window = host.Open();
        Exception? error = null;
        var worker = new Thread(() => error = Record.Exception(window.Dispose));
        worker.Start();
        worker.Join();

        Assert.IsType<InvalidOperationException>(error);
        Assert.True(host.Alive);
        Assert.True(host.GpuHoldsWindow);
        Assert.True(host.CommandsAlive);

        window.Dispose();
        Assert.False(host.Alive);
    }

    [Theory]
    [InlineData("record")]
    [InlineData("prepare")]
    [InlineData("filter")]
    public void SilkDisposeRefusesFrameCallbacksBeforeTeardown(string phase)
    {
        var host = new Host { RenderOneFrame = true };
        var window = host.Open();
        window.RendererInitializesSwapchain = true;
        window.BackgroundThrottle = BackgroundThrottlePolicy.Disabled;
        if (phase == "filter") window.InputFilter = input => { Check(); return input; };
        window.Run(phase == "record" ? _ => Check() : _ => { }, phase == "prepare" ? _ => Check() : null);
        Assert.False(window.Exists);
        Assert.True(host.Alive);

        window.Dispose();
        Assert.False(host.Alive);

        void Check()
        {
            Assert.Throws<InvalidOperationException>(window.Dispose);
            Assert.True(host.Alive);
            Assert.True(host.GpuHoldsWindow);
            Assert.True(host.CommandsAlive);
            window.Close();
        }
    }

    [Fact]
    public void InconclusiveFullscreenCloseMinimizesTheBorrowedWindow()
    {
        var failure = new PendingCloseException();
        var host = new Host { State = WindowState.Fullscreen, GpuCloseFailure = failure };
        var window = host.Open();
        window.Show();

        Assert.Same(failure, Record.Exception(window.Dispose));
        Assert.Equal(WindowState.Minimized, host.State);
        Assert.False(host.Visible);
        Assert.True(host.Alive);

        host.GpuCloseFailure = null;
        window.Dispose();
    }

    [Fact]
    public void FramebufferResizeStopsReachingTheGpuOnceDisposalBegins()
    {
        var failure = new PendingCloseException();
        var host = new Host { GpuCloseFailure = failure };
        var window = host.Open();
        window.Show();
        host.ResizeFramebuffer(800, 600);
        Assert.Equal((800u, 600u), host.Drawable);

        Assert.Same(failure, Record.Exception(window.Dispose));
        host.ResizeFramebuffer(960, 720);
        Assert.Equal((800u, 600u), host.Drawable);

        host.GpuCloseFailure = null;
        window.Dispose();
    }

    [Fact]
    public void GpuCleanupFailureSurfacesAfterTheReleasedWindowIsDestroyed()
    {
        var failure = new InvalidOperationException();
        var host = new Host { GpuCloseFailure = failure };
        var window = host.Open();

        var error = Assert.Throws<GpuDiagnosticFailureException>(window.Dispose);

        Assert.Same(failure, Assert.Single(error.Failures).Error);
        Assert.True(host.GpuClosedWhileWindowAlive);
        Assert.False(host.Alive);
    }

    [Fact]
    public void ShowPublishesFramebufferPixelsWithoutAResizeEvent()
    {
        var host = new Host();
        using var window = host.Open();

        Assert.Null(host.Drawable);
        window.Show();

        Assert.True(host.Visible);
        Assert.Equal((960u, 720u), host.Drawable);
        Assert.Equal((480, 360), (window.WindowWidth, window.WindowHeight));
    }

    [Fact]
    public void ServicingTheWindowOutsideRunPublishesAPendingResize()
    {
        var host = new Host { ResizeDuringEvents = true };
        using var window = host.Open();
        window.Show();

        window.ServiceWindow();

        Assert.Equal((800u, 600u), host.Drawable);
    }

    [Theory]
    [InlineData(WindowState.Normal, WindowBorder.Resizable)]
    [InlineData(WindowState.Normal, WindowBorder.Hidden)]
    [InlineData(WindowState.Minimized, WindowBorder.Resizable)]
    [InlineData(WindowState.Maximized, WindowBorder.Resizable)]
    [InlineData(WindowState.Fullscreen, WindowBorder.Hidden)]
    public void HostStateKeepsTheNamesSilkGives(WindowState state, WindowBorder border)
    {
        using var window = new Host { State = state, Border = border }.Open();

        Assert.Equal((state.ToString(), border.ToString()), (window.HostState.State.ToString(), window.HostState.Border.ToString()));
    }

    [Fact]
    public void AttachedMonitorIsTheOneSilkNames()
    {
        var host = new Host();
        using var window = host.Open();
        Assert.Null(window.AttachedMonitorBounds);

        host.Monitor = CallbackProxy.Create<IMonitor>((_, _) => new Rectangle<int>(-1920, 40, 1920, 1080));
        Assert.Equal((-1920, 40, 1920, 1080), window.AttachedMonitorBounds);

        host.Monitor = CallbackProxy.Create<IMonitor>((_, _) => new Rectangle<int>(-1920, 40, 0, 0));
        Assert.Equal((-1920, 40, 0, 0), window.AttachedMonitorBounds);
    }

    sealed class Host : IGpuDevice, IGpuCloseDrain
    {
        bool _closing;
        bool _closeDrainCompleted;
        bool _inRenderLoop;
        bool _refreshing;
        Action? _loopStep;
        Action<double>? _render;
        Action<Vector2D<int>>? _framebufferResize;
        internal bool Alive { get; private set; } = true;
        internal bool InputAlive { get; private set; } = true;
        internal bool GpuHoldsWindow { get; private set; } = true;
        internal bool CommandsAlive { get; private set; } = true;
        internal bool Visible { get; private set; }
        internal bool GpuClosedWhileWindowAlive { get; private set; }
        internal (uint, uint)? Drawable { get; private set; }

        internal GpuBackendKind Backend { get; init; } = GpuBackendKind.VulkanNative;
        internal bool HideFails { get; init; }
        internal bool ResizeWhileHiding { get; init; }
        internal bool ResizeDuringEvents { get; init; }
        internal bool RenderOneFrame { get; init; }
        internal bool RefreshDuringEvents { get; init; }
        internal bool RefreshReturned { get; private set; }
        internal WindowState State { get; set; }
        internal WindowBorder Border { get; init; }
        internal IMonitor? Monitor { get; set; }
        internal Exception? GpuCloseFailure { get; set; }
        internal Exception? DrainFailure { get; set; }
        internal bool CanDrain { get; set; }
        internal Exception? WindowDestroyFailure { get; set; }
        internal Action? OnEvents { get; set; }
        internal GpuCloseRetry CloseRetry { get; init; } = new() { LimitMilliseconds = 0 };
        internal AppWindow Open() => new(CallbackProxy.Create<IWindow>(WindowCall), this,
            CallbackProxy.Create<IInputContext>(InputCall)) { CloseRetry = CloseRetry };

        internal void ResizeFramebuffer(int width, int height) => _framebufferResize?.Invoke(new(width, height));

        object? InputCall(string member, object?[] args)
        {
            switch (member)
            {
                case "get_Mice": return Array.Empty<IMouse>();
                case "get_Gamepads": return Array.Empty<IGamepad>();
                case "Dispose": InputAlive = false; return null;
                default: throw new InvalidOperationException(member);
            }
        }

        object? WindowCall(string member, object?[] args)
        {
            switch (member)
            {
                case "get_IsClosing": return _closing;
                case "get_Native": return null;
                case "get_Size": return new Vector2D<int>(480, 360);
                case "get_Position": return default(Vector2D<int>);
                case "get_FramebufferSize": return Visible ? new Vector2D<int>(960, 720) : default(Vector2D<int>);
                case "get_WindowState": return State;
                case "get_WindowBorder": return Border;
                case "get_Monitor": return Monitor;
                case "set_WindowState": State = (WindowState)args[0]!; return null;
                case "set_IsVisible":
                    bool visible = (bool)args[0]!;
                    if (!visible && HideFails) throw new InvalidOperationException();
                    if (visible || State != WindowState.Fullscreen) Visible = visible;
                    if (!visible && ResizeWhileHiding) ResizeFramebuffer(800, 600);
                    return null;
                case "Run":
                    _loopStep = (Action)args[0]!;
                    try
                    {
                        _loopStep();
                        if (!_closing) throw new InvalidOperationException("The fixture loop did not stop after its frame.");
                    }
                    finally { _loopStep = null; }
                    return null;
                case "Close": _closing = true; return null;
                case "DoEvents":
                    _inRenderLoop = true;
                    OnEvents?.Invoke();
                    if (ResizeDuringEvents) ResizeFramebuffer(800, 600);
                    if (RefreshDuringEvents && !_refreshing && _loopStep is not null)
                    {
                        _refreshing = true;
                        try { _loopStep(); RefreshReturned = true; }
                        finally { _refreshing = false; }
                    }
                    if (!RenderOneFrame) _closing = true;
                    _inRenderLoop = false;
                    return null;
                case "DoRender":
                    _inRenderLoop = true;
                    _render?.Invoke(0);
                    _inRenderLoop = false;
                    return null;
                case "DoUpdate": return null;
                case "Reset":
                case "Dispose":
                    if (_inRenderLoop) throw new InvalidOperationException();
                    if (GpuHoldsWindow) throw new InvalidOperationException();
                    if (WindowDestroyFailure is not null) throw WindowDestroyFailure;
                    Alive = false;
                    return null;
                case "Initialize": return null;
                case "add_Render": _render += (Action<double>)args[0]!; return null;
                case "remove_Render": _render -= (Action<double>)args[0]!; return null;
                case "add_Move" or "add_Resize": return null;
                case "remove_Move" or "remove_Resize": return null;
                case "add_FramebufferResize": _framebufferResize += (Action<Vector2D<int>>)args[0]!; return null;
                default: throw new InvalidOperationException(member);
            }
        }

        GpuBackendKind IGpuDevice.Backend => Backend;
        GpuCapabilities IGpuDevice.Capabilities => default;
        IGpuFramebuffer? IGpuDevice.SwapchainFramebuffer => null;
        IGpuSampler IGpuDevice.PointSampler => throw new NotSupportedException();
        IGpuSampler IGpuDevice.LinearSampler => throw new NotSupportedException();
        bool IGpuDevice.SyncToVerticalBlank { get; set; }

        IGpuResourceFactory IGpuDevice.Factory => CallbackProxy.Create<IGpuResourceFactory>((name, _) =>
        {
            if (name != "CreateCommandList") throw new InvalidOperationException(name);
            return CallbackProxy.Create<IGpuCommandList>((command, _) =>
            {
                if (command == nameof(IDisposable.Dispose)) CommandsAlive = false;
                return null;
            });
        });

        void IDisposable.Dispose()
        {
            GpuClosedWhileWindowAlive = Alive;
            if (GpuCloseFailure is IGpuCloseOutcome { CloseInconclusive: true }) throw GpuCloseFailure;
            GpuHoldsWindow = false;
            if (GpuCloseFailure is not null) throw GpuCloseFailure;
        }

        void IGpuDevice.ResizeSwapchain(uint width, uint height) => Drawable = (width, height);
        void IGpuDevice.Submit(IGpuCommandList commands) { }
        void IGpuDevice.Submit(IGpuCommandList commands, IGpuFence fence) => throw new NotSupportedException();
        void IGpuDevice.Present() { }
        void IGpuCloseDrain.DrainForClose()
        {
            if (!CanDrain && DrainFailure is not null) throw DrainFailure;
            _closeDrainCompleted = true;
        }

        void IGpuDevice.WaitForIdle()
        {
            if (!_closeDrainCompleted && DrainFailure is IGpuCloseOutcome { CloseInconclusive: true })
                throw new InvalidOperationException("An unbounded wait reached a pending GPU submission.");
        }
        void IGpuDevice.UpdateBuffer<T>(IGpuBuffer buffer, uint offset, ReadOnlySpan<T> data) => throw new NotSupportedException();
        void IGpuDevice.UpdateBuffer<T>(IGpuBuffer buffer, uint offset, T[] data) => throw new NotSupportedException();
        void IGpuDevice.UpdateBuffer<T>(IGpuBuffer buffer, uint offset, in T data) => throw new NotSupportedException();
        void IGpuDevice.UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height)
            => throw new NotSupportedException();
        void IGpuDevice.UpdateTexture(IGpuTexture texture, byte[] data, uint x, uint y, uint width, uint height,
            uint mipLevel, uint arrayLayer) => throw new NotSupportedException();
        MappedData IGpuDevice.Map(IGpuTexture staging, GpuMapMode mode) => throw new NotSupportedException();
        MappedData IGpuDevice.Map(IGpuBuffer staging, GpuMapMode mode) => throw new NotSupportedException();
        void IGpuDevice.Unmap(IGpuTexture staging) => throw new NotSupportedException();
        void IGpuDevice.Unmap(IGpuBuffer staging) => throw new NotSupportedException();
    }

    sealed class PendingCloseException(bool hidingReturnsFrames = true) : Exception, IGpuCloseOutcome
    {
        bool IGpuCloseOutcome.CloseInconclusive => true;
        bool IGpuCloseOutcome.HidingReturnsFrames => hidingReturnsFrames;
    }

    public class CallbackProxy : DispatchProxy
    {
        Func<string, object?[], object?> _call = null!;

        internal static T Create<T>(Func<string, object?[], object?> call) where T : class
        {
            var proxy = Create<T, CallbackProxy>();
            ((CallbackProxy)(object)proxy)._call = call;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => _call(targetMethod!.Name, args ?? []);
    }
}
