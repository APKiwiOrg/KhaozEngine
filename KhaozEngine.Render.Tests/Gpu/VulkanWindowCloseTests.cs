using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Gpu.Vulkan.Internal;
using KhaozEngine.Probes.VulkanWindow;
using KhaozEngine.Windowing;
using Silk.NET.Core.Contexts;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Windowing;
using Xunit;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace KhaozEngine.Tests.Gpu;

[Trait("Issue", "2120")]
public sealed class VulkanWindowCloseTests
{
    [Theory]
    [InlineData(Result.Success)]
    [InlineData(Result.ErrorDeviceLost)]
    public void CloseReleasesNativeOwnershipAndReportsThePresentWaitLoss(Result result)
    {
        using var driver = new CloseDriver(result);
        VulkanDeviceFixture fixture = Open(driver, out var lease, out var loss);

        fixture.Dispose();
        fixture.Dispose();

        Assert.Equal(result, loss.ObservedResult);
        Assert.True(fixture.Semaphore.Disposed);
        Assert.False(driver.DeviceAlive);
        Assert.False(driver.SurfaceAlive);
        Assert.False(driver.InstanceAlive);
        Assert.False(driver.DestroyedWithDependents);
        Assert.True(lease.IsReleased);

        SmokeClose close = SmokeClose.Read(validationClosed: true, fixture.Device);
        if (result == Result.Success)
        {
            Assert.True(close.Closed);
            Assert.Null(close.Error);
            return;
        }

        Assert.False(close.Closed);
        Assert.NotNull(close.Error);
        Assert.Equal("close", close.Error.Operation);
        Assert.Equal("vkWaitForFences (present)", close.Error.Call);
        Assert.Equal((int)result, close.Error.Result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("vkDestroySampler")]
    [InlineData("vkDestroyPipelineCache")]
    public void DeviceDestructionRequiresEveryMandatoryChildRelease(string? failingCall)
    {
        using var driver = new CloseDriver(Result.Success);
        VulkanDeviceFixture fixture = Open(driver, out var lease, out _);
        fixture.ResourceApi.FailOn = failingCall;
        if (failingCall == "vkDestroyPipelineCache")
            fixture.PipelineApi.OnDestroyCache = () => throw new OutOfMemoryException();

        Exception? error = Record.Exception(fixture.Dispose);

        Assert.False(driver.DestroyedWithDependents);
        Assert.True(fixture.Semaphore.Disposed);
        if (failingCall is null)
        {
            Assert.Null(error);
            Assert.False(driver.DeviceAlive);
            Assert.False(driver.SurfaceAlive);
            Assert.False(driver.InstanceAlive);
            Assert.True(lease.IsReleased);
            return;
        }

        Assert.Equal(failingCall == "vkDestroySampler", fixture.ResourceApi.Live.Count > 0);
        if (failingCall == "vkDestroySampler") Assert.Single(fixture.ResourceApi.Live);
        Assert.Equal(failingCall == "vkDestroyPipelineCache", fixture.PipelineApi.DestroyedCaches.Count == 0);
        var refusal = Assert.IsType<VulkanResultException>(error);
        Assert.Equal(VulkanResultRefusal.PresentationCloseInconclusive, refusal.Reason);
        Assert.Equal(failingCall, refusal.Call);
        Assert.Equal(2UL, refusal.DeviceHandle);
        Assert.Equal(GpuWindowKind.X11, refusal.WindowKind);
        Assert.True(driver.DeviceAlive);
        Assert.True(driver.SurfaceAlive);
        Assert.True(driver.InstanceAlive);
        Assert.False(lease.IsReleased);
    }

    [Theory]
    [InlineData(Result.Success)]
    [InlineData(Result.ErrorDeviceLost)]
    public void FailedSurfaceReleaseReportsTheRefusalAndAnyDeviceLoss(Result waitResult)
    {
        using var driver = new CloseDriver(waitResult) { FailSurfaceRelease = true };
        VulkanDeviceFixture fixture = Open(driver, out var lease, out _);
        var host = DispatchProxy.Create<IWindow, CloseHost>();
        var window = new AppWindow(host, fixture.Device) { CloseRetry = new() { LimitMilliseconds = 0 } };

        var failure = Assert.Throws<VulkanResultException>(window.Dispose);
        var context = new GpuDeviceContext(fixture.Device, null, null,
            new(GpuBackendKind.VulkanNative, GpuBackendSource.OsProbe, null), ownsDevice: true);
        var subsequent = Assert.Throws<GpuCloseException>(context.Dispose);

        Assert.Equal(VulkanResultRefusal.PresentationCloseInconclusive, failure.Reason);
        Assert.Equal(GpuCloseRefusal.Unrecoverable, ((IGpuCloseOutcome)failure).CloseRefusal);
        Assert.Equal(GpuCloseRefusal.Unrecoverable, subsequent.Reason);
        Assert.True(subsequent.MayHideWindow);
        Assert.Equal(GpuWindowKind.X11, subsequent.WindowKind);
        Assert.Same(failure, Assert.Single(subsequent.Failures).Error);
        Assert.Equal("vkDestroySurfaceKHR", failure.Call);
        Assert.Null(failure.DeviceHandle);
        Assert.Equal(GpuWindowKind.X11, failure.WindowKind);
        Assert.False(driver.DeviceAlive);
        Assert.True(driver.SurfaceAlive);
        Assert.True(driver.InstanceAlive);
        Assert.False(driver.DestroyedWithDependents);
        Assert.False(lease.IsReleased);
        Assert.True(((CloseHost)(object)host).Alive);

        SmokeClose close = SmokeClose.Read(validationClosed: false, fixture.Device, failure);
        Assert.False(close.Closed);
        Assert.Equal(1, close.ExitCode);
        if (waitResult == Result.Success)
        {
            Assert.Equal("vkDestroySurfaceKHR", close.Error?.Call);
            Assert.Null(close.CleanupError);
            return;
        }

        Assert.Equal("vkWaitForFences (present)", close.Error?.Call);
        Assert.Equal((int)waitResult, close.Error?.Result);
        Assert.Equal("vkDestroySurfaceKHR", close.CleanupError?.Call);
        Assert.Equal(nameof(VulkanResultRefusal.PresentationCloseInconclusive), close.CleanupError?.Reason);
        Assert.Null(close.CleanupError?.Result);
    }

    public class CloseHost : DispatchProxy
    {
        internal bool Alive { get; private set; } = true;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "add_FramebufferResize") return null;
            if (method?.Name == nameof(IDisposable.Dispose))
            {
                Alive = false;
                return null;
            }

            throw new InvalidOperationException(method?.Name);
        }
    }

    [Fact]
    public void InconclusivePresentWaitRetainsNativeOwnershipAndReportsTheDriverResult()
    {
        using var driver = new CloseDriver(Result.ErrorOutOfHostMemory);
        VulkanDeviceFixture fixture = Open(driver, out var lease, out var loss);

        var context = new GpuDeviceContext(fixture.Device, null, null,
            new(GpuBackendKind.VulkanNative, GpuBackendSource.OsProbe, null), ownsDevice: true);
        var close = Assert.Throws<GpuCloseException>(context.Dispose);
        Assert.Equal(GpuCloseRefusal.Unrecoverable, close.Reason);
        Assert.True(close.MayHideWindow);
        Assert.Equal(GpuWindowKind.X11, close.WindowKind);
        var failure = Assert.IsType<VulkanResultException>(Assert.Single(close.Failures).Error);
        var subsequent = Assert.Throws<GpuCloseException>(context.Dispose);
        Assert.Equal(close.Reason, subsequent.Reason);
        Assert.Same(failure, Assert.Single(subsequent.Failures).Error);

        Assert.Equal(VulkanResultRefusal.PresentationCloseInconclusive, failure.Reason);
        Assert.Equal((int)Result.ErrorOutOfHostMemory, failure.ResultCode);
        Assert.Equal("vkWaitForFences (present)", failure.Call);
        Assert.Equal(2UL, failure.DeviceHandle);
        Assert.Equal(GpuWindowKind.X11, failure.WindowKind);
        Assert.True(driver.DeviceAlive);
        Assert.True(driver.SurfaceAlive);
        Assert.True(driver.InstanceAlive);
        Assert.True(driver.HasSwapchainObjects);
        Assert.False(lease.IsReleased);
        Assert.False(loss.IsLost);
    }

    [Theory]
    [InlineData(false, Result.Success)]
    [InlineData(false, Result.ErrorOutOfHostMemory)]
    [InlineData(true, Result.Success)]
    [InlineData(true, Result.ErrorOutOfHostMemory)]
    public void CloseAccountsForGenerationsWhoseEarlierRetirementFailed(bool recreate, Result releaseResult)
    {
        using var driver = new CloseDriver(Result.Success);
        var swapchains = new FakeVulkanSwapchainApi { SupportsPresentFences = true, HoldPresentation = true };
        VulkanDeviceFixture fixture = Open(driver, out var lease, out _, swapchains);
        swapchains.BeforeDestroyImageView = () =>
        {
            swapchains.BeforeDestroyImageView = null;
            VulkanResultCodes.Require(releaseResult, "release_swapchain_view");
        };
        driver.Surfaces.Report = recreate ? FakeVulkanSurfaceApi.Desktop(640, 480) : FakeVulkanSurfaceApi.Minimised();
        fixture.Device.ResizeSwapchain(640, 480);

        Exception? retirementError = Record.Exception(fixture.Device.Present);
        Exception? closeError = Record.Exception(fixture.Dispose);

        Assert.False(driver.DestroyedWithDependents);
        Assert.Empty(swapchains.DestroyedWhileInUse);
        if (releaseResult == Result.Success)
        {
            Assert.Null(retirementError);
            Assert.Null(closeError);
            Assert.False(driver.DeviceAlive);
            Assert.True(lease.IsReleased);
            return;
        }

        Assert.Equal((int)releaseResult, Assert.IsType<VulkanResultException>(retirementError).ResultCode);
        var refusal = Assert.IsType<VulkanResultException>(closeError);
        Assert.Equal(VulkanResultRefusal.PresentationCloseInconclusive, refusal.Reason);
        Assert.Equal((int)releaseResult, refusal.ResultCode);
        Assert.Equal("release_swapchain_view", refusal.Call);
        Assert.Equal(2UL, refusal.DeviceHandle);
        Assert.Equal(GpuWindowKind.X11, refusal.WindowKind);
        Assert.Single(swapchains.LiveSwapchains);
        Assert.Single(swapchains.LiveViews);
        Assert.Empty(swapchains.LivePresentFences);
        Assert.Empty(swapchains.LiveSemaphores);
        Assert.True(driver.DeviceAlive);
        Assert.True(driver.SurfaceAlive);
        Assert.True(driver.InstanceAlive);
        Assert.False(lease.IsReleased);
    }

    [Fact]
    [Trait("Issue", "2402")]
    public void HeadlessTeardownFailureKeepsTheDeviceAndInstanceAndRethrowsTheOriginalError()
    {
        var original = new InvalidOperationException();
        using var driver = new CloseDriver(Result.Success);
        var lease = AcquireInstance(driver, windowed: false);
        var fixture = new VulkanDeviceFixture(instance: lease, device: new Device(2));
        fixture.PipelineApi.OnDestroyCache = () => throw original;
        var context = new GpuDeviceContext(fixture.Device, null, null,
            new(GpuBackendKind.VulkanNative, GpuBackendSource.OsProbe, null), ownsDevice: true);

        var first = Assert.Throws<GpuCloseException>(context.Dispose);
        Assert.Equal(GpuCloseRefusal.Unrecoverable, first.Reason);
        Assert.Null(first.WindowKind);
        Assert.Same(original, Assert.Single(first.Failures).Error);

        var second = Assert.Throws<GpuCloseException>(context.Dispose);
        Assert.Equal(first.Reason, second.Reason);
        Assert.Same(original, Assert.Single(second.Failures).Error);
        Assert.Same(original, Record.Exception(fixture.Dispose));
        Assert.True(driver.DeviceAlive);
        Assert.True(driver.InstanceAlive);
        Assert.False(lease.IsReleased);
    }

    [Fact]
    public void FinalCloseCanFinishAfterAPreClosePresentWaitFails()
    {
        using var driver = new CloseDriver(Result.ErrorOutOfHostMemory);
        VulkanDeviceFixture fixture = Open(driver, out var lease, out _);
        driver.Surfaces.Report = FakeVulkanSurfaceApi.Minimised();
        fixture.Device.ResizeSwapchain(0, 0);

        var failure = Assert.Throws<VulkanResultException>(fixture.Device.Present);

        Assert.Equal((int)Result.ErrorOutOfHostMemory, failure.ResultCode);
        Assert.Equal("vkWaitForFences (present)", failure.Call);
        Assert.True(driver.HasSwapchainObjects);

        driver.PresentWaitResult = Result.Success;
        fixture.Dispose();

        Assert.False(driver.DestroyedWithDependents);
        Assert.False(driver.DeviceAlive);
        Assert.False(driver.SurfaceAlive);
        Assert.False(driver.InstanceAlive);
        Assert.True(lease.IsReleased);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SmokeFinalizationPreservesTheFrameFailureAndLossWhenDisposalReturnsOrThrows(bool failDisposal)
    {
        using var driver = new CloseDriver(Result.ErrorDeviceLost) { FailInstanceRelease = failDisposal };
        VulkanDeviceFixture fixture = Open(driver, out _, out _);
        var host = DispatchProxy.Create<IWindow, CloseHost>();

        SmokeClose close = SmokeRun.Run(() => new AppWindow(host, fixture.Device), _ =>
            VulkanResultCodes.Require(Result.ErrorOutOfDeviceMemory, "vkQueuePresentKHR"),
            () => "initial", () => true);

        Assert.False(close.Closed);
        Assert.Equal(1, close.ExitCode);
        Assert.Equal("initial", close.Error?.Operation);
        Assert.Equal("vkQueuePresentKHR", close.Error?.Call);
        Assert.Equal((int)Result.ErrorOutOfDeviceMemory, close.Error?.Result);
        Assert.Equal("close", close.DeviceLoss?.Operation);
        Assert.Equal("vkWaitForFences (present)", close.DeviceLoss?.Call);
        Assert.Equal((int)Result.ErrorDeviceLost, close.DeviceLoss?.Result);
        if (failDisposal)
        {
            Assert.Equal("close", close.CleanupError?.Operation);
            Assert.Equal(nameof(GpuDiagnosticFailureException), close.CleanupError?.Type);
        }
        else
        {
            Assert.Null(close.CleanupError);
        }

        Assert.False(driver.DestroyedWithDependents);
        Assert.False(driver.DeviceAlive);
        Assert.False(driver.SurfaceAlive);
        Assert.False(driver.InstanceAlive);
        Assert.False(((CloseHost)(object)host).Alive);
    }

    static VulkanInstanceLease<VulkanInstance> AcquireInstance(CloseDriver driver, bool windowed)
    {
        var vk = new Vk(driver);
        var instance = new VulkanInstance(vk, new Instance(1), 0, default, null, [], default);
        var owner = new VulkanInstanceRefCount<VulkanInstance>(_ => instance, entry =>
        {
            entry.Dispose();
            if (driver.FailInstanceRelease) throw new InvalidOperationException();
        });
        return owner.Acquire(new VulkanInstanceKey(windowed, GpuWindowKind.X11, VulkanValidationMode.Off));
    }

    static VulkanDeviceFixture Open(CloseDriver driver, out VulkanInstanceLease<VulkanInstance> lease,
        out VulkanDeviceLossLatch loss, FakeVulkanSwapchainApi? swapchains = null)
    {
        lease = AcquireInstance(driver, windowed: true);
        var vk = lease.Value.Api;
        var device = new Device(2);
        var liveness = new DeviceLiveness();
        var ownership = new DeviceLiveness();
        loss = new VulkanDeviceLossLatch(liveness);
        IVulkanSwapchainApi api = swapchains is not null ? swapchains
            : new VulkanSwapchainApi(vk, device, new Queue(3), loss, liveness, true, new KhrSwapchain(driver), ownership);
        var window = new VulkanWindowedParts(driver.Surfaces, api, FakeVulkanSurfaceApi.Handle, new(1280, 720), true,
            VulkanAcquireMode.Semaphore, GpuWindowKind.X11, ownership);
        var fixture = new VulkanDeviceFixture(windowed: window, liveness: liveness, loss: loss,
            instance: lease, device: device);
        driver.HasOtherDeviceChildren = () => fixture.ResourceApi.Live.Count != 0
            || fixture.PipelineApi.DestroyedCaches.Count == 0
            || swapchains is not null && (swapchains.LiveSwapchains.Count > 0 || swapchains.LiveViews.Count > 0
                || swapchains.LivePresentFences.Count > 0 || swapchains.LiveSemaphores.Count > 0);
        using var list = fixture.OpenList(new FakeVulkanRenderApi());
        list.SetFramebuffer(fixture.Device.SwapchainFramebuffer!);
        list.End();
        fixture.Device.Submit(list);
        fixture.Device.Present();
        return fixture;
    }

    sealed unsafe class CloseDriver : INativeContext
    {
        readonly Dictionary<string, Delegate> _calls;
        readonly HashSet<ulong> _views = [];
        readonly HashSet<ulong> _fences = [];
        readonly HashSet<ulong> _semaphores = [];
        ulong _next = 10;
        ulong _presentFence;
        ulong _swapchain;
        internal bool DeviceAlive { get; private set; } = true;
        internal bool SurfaceAlive { get; private set; } = true;
        internal bool InstanceAlive { get; private set; } = true;
        internal bool DestroyedWithDependents { get; private set; }
        internal bool FailSurfaceRelease { get; init; }
        internal bool FailInstanceRelease { get; init; }
        internal Result PresentWaitResult { get; set; }
        internal FakeVulkanSurfaceApi Surfaces { get; }
        internal Func<bool> HasOtherDeviceChildren { get; set; } = () => false;
        internal bool HasSwapchainObjects => _swapchain != 0 && _views.Count > 0 && _fences.Count > 0
            && _semaphores.Count > 0;

        internal CloseDriver(Result waitResult)
        {
            Surfaces = new() { OnDestroySurface = DestroySurface };
            PresentWaitResult = waitResult;
            _calls = new()
            {
                ["vkCreateSwapchainKHR"] = new Create((_, _, _, handle) => { *handle = _swapchain = _next++; return Result.Success; }),
                ["vkGetSwapchainImagesKHR"] = new Images((_, _, count, images) =>
                {
                    *count = 3;
                    if (images is not null)
                        for (uint i = 0; i < *count; i++) images[i] = new Image(100 + i);
                    return Result.Success;
                }),
                ["vkCreateImageView"] = CreateTracked(_views),
                ["vkCreateSemaphore"] = CreateTracked(_semaphores),
                ["vkCreateFence"] = CreateTracked(_fences),
                ["vkAcquireNextImageKHR"] = new Acquire((_, _, _, _, _, index) => { *index = 0; return Result.Success; }),
                ["vkQueuePresentKHR"] = new Present((_, info) =>
                {
                    _presentFence = ((SwapchainPresentFenceInfoKHR*)info->PNext)->PFences[0].Handle;
                    return Result.Success;
                }),
                ["vkWaitForFences"] = new Wait((_, _, fence, _, _) => fence->Handle == _presentFence ? PresentWaitResult : Result.Success),
                ["vkQueueSubmit"] = new Submit((_, _, _, _) => Result.Success),
                ["vkDeviceWaitIdle"] = new WaitIdle(_ => Result.Success),
                ["vkDestroyImageView"] = DestroyTracked(_views),
                ["vkDestroySemaphore"] = DestroyTracked(_semaphores),
                ["vkDestroyFence"] = DestroyTracked(_fences),
                ["vkDestroySwapchainKHR"] = new Destroy((_, handle, _) =>
                {
                    DestroyedWithDependents |= !DeviceAlive || !SurfaceAlive || _views.Count != 0 || handle != _swapchain;
                    _swapchain = 0;
                }),
                ["vkDestroyDevice"] = new DestroyParent((_, _) =>
                {
                    DestroyedWithDependents |= !DeviceAlive || _swapchain != 0 || _views.Count != 0
                        || _fences.Count != 0 || _semaphores.Count != 0 || HasOtherDeviceChildren();
                    DeviceAlive = false;
                }),
                ["vkDestroyInstance"] = new DestroyParent((_, _) =>
                {
                    DestroyedWithDependents |= !InstanceAlive || DeviceAlive || SurfaceAlive;
                    InstanceAlive = false;
                }),
            };
        }

        Create CreateTracked(HashSet<ulong> handles) => (_, _, _, handle) =>
        {
            *handle = _next++;
            handles.Add(*handle);
            return Result.Success;
        };

        Destroy DestroyTracked(HashSet<ulong> handles)
            => (_, handle, _) => DestroyedWithDependents |= !DeviceAlive || !handles.Remove(handle);

        internal void DestroySurface()
        {
            DestroyedWithDependents |= !SurfaceAlive || DeviceAlive || _swapchain != 0;
            if (FailSurfaceRelease) throw new InvalidOperationException();
            SurfaceAlive = false;
        }

        public nint GetProcAddress(string proc, int? slot = null)
            => TryGetProcAddress(proc, out nint address, slot) ? address : throw new EntryPointNotFoundException(proc);

        public bool TryGetProcAddress(string proc, out nint addr, int? slot = null)
        {
            addr = _calls.TryGetValue(proc, out Delegate? call) ? Marshal.GetFunctionPointerForDelegate(call) : 0;
            return addr != 0;
        }

        public void Dispose() { }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate Result Create(Device device, void* info, AllocationCallbacks* allocator, ulong* handle);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate Result Images(Device device, SwapchainKHR swapchain, uint* count, Image* images);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate Result Acquire(Device device, SwapchainKHR swapchain, ulong timeout, Semaphore semaphore, Fence fence, uint* index);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate Result Present(Queue queue, PresentInfoKHR* info);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate Result Wait(Device device, uint count, Fence* fences, uint waitAll, ulong timeout);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate Result Submit(Queue queue, uint count, SubmitInfo* submits, Fence fence);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate Result WaitIdle(Device device);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate void Destroy(Device device, ulong handle, AllocationCallbacks* allocator);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate void DestroyParent(nint handle, AllocationCallbacks* allocator);
    }
}
