using System;
using System.Reflection;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Windowing;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Xunit;

namespace KhaozEngine.Tests.Windowing;

public sealed class SilkWindowLifecycleTests
{
    [Fact]
    public void RunKeepsTheBorrowedWindowUntilGpuClose()
    {
        var host = new Host();
        using (var window = host.Open())
        {
            window.Run(_ => throw new InvalidOperationException());
            Assert.True(host.Alive);
        }

        Assert.True(host.GpuClosedWhileWindowAlive);
        Assert.False(host.Alive);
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
        Assert.Equal(hideFails, host.Visible);
        Assert.True(host.GpuClosedWhileWindowAlive);
        Assert.Equal(backend, window.BackendSelection.Backend);

        host.GpuCloseFailure = null;
        window.Dispose();
        Assert.False(host.Alive);

        window.Dispose();
        Assert.True(host.GpuClosedWhileWindowAlive);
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

    sealed class Host
    {
        bool _closing;
        internal bool Alive { get; private set; } = true;
        internal bool Visible { get; private set; }
        internal bool GpuClosedWhileWindowAlive { get; private set; }
        internal (uint, uint)? Drawable { get; private set; }

        internal GpuBackendKind Backend { get; init; } = GpuBackendKind.VulkanNative;
        internal bool HideFails { get; init; }
        internal Exception? GpuCloseFailure { get; set; }
        internal AppWindow Open() => new(CallbackProxy.Create<IWindow>(WindowCall),
            CallbackProxy.Create<IGpuDevice>(GpuCall));

        object? WindowCall(string member, object?[] args)
        {
            switch (member)
            {
                case "get_IsClosing": return _closing;
                case "get_Size": return new Vector2D<int>(480, 360);
                case "get_FramebufferSize": return Visible ? new Vector2D<int>(960, 720) : default(Vector2D<int>);
                case "set_IsVisible":
                    bool visible = (bool)args[0]!;
                    if (!visible && HideFails) throw new InvalidOperationException();
                    Visible = visible;
                    return null;
                case "Run": ((Action)args[0]!)(); return null;
                case "DoEvents": _closing = true; return null;
                case "Reset":
                case "Dispose": Alive = false; return null;
                case "Initialize":
                case "add_Render":
                case "remove_Render": return null;
                default: throw new InvalidOperationException(member);
            }
        }

        object? GpuCall(string member, object?[] args)
        {
            switch (member)
            {
                case "get_Backend": return Backend;
                case "get_Capabilities": return default(GpuCapabilities);
                case "get_Factory": return CallbackProxy.Create<IGpuResourceFactory>((name, _) => name == "CreateCommandList"
                    ? CallbackProxy.Create<IGpuCommandList>((_, _) => null)
                    : throw new InvalidOperationException(name));
                case "ResizeSwapchain": Drawable = ((uint)args[0]!, (uint)args[1]!); return null;
                case "Dispose":
                    GpuClosedWhileWindowAlive = Alive;
                    if (GpuCloseFailure is not null) throw GpuCloseFailure;
                    return null;
                default: throw new InvalidOperationException(member);
            }
        }
    }

    sealed class PendingCloseException : Exception, IGpuCloseOutcome
    {
        bool IGpuCloseOutcome.CloseInconclusive => true;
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
