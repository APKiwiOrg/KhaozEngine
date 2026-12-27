using System;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;

namespace KhaozEngine.Tests.Gpu;

internal sealed class RecorderDrainTrackingDevice(CppMetalDevice inner) : IGpuDevice, IGpuFencedReadback, IGpuSwapchainCapture
{
    public long WaitForIdleCalls { get; private set; }
    public GpuBackendKind Backend => inner.Backend;
    public GpuCapabilities Capabilities => inner.Capabilities;
    public GpuDeviceCounters Counters => inner.Counters;
    public IGpuResourceFactory Factory => inner.Factory;
    public IGpuFramebuffer? SwapchainFramebuffer => inner.SwapchainFramebuffer;
    public IGpuSampler PointSampler => inner.PointSampler;
    public IGpuSampler LinearSampler => inner.LinearSampler;
    public bool SyncToVerticalBlank { get => inner.SyncToVerticalBlank; set => inner.SyncToVerticalBlank = value; }
    public bool SwapchainCopySourceRequested { get => Capture.SwapchainCopySourceRequested; set => Capture.SwapchainCopySourceRequested = value; }
    public bool SwapchainCopySupported => Capture.SwapchainCopySupported;
    public bool SwapchainCopyable => Capture.SwapchainCopyable;
    IGpuSwapchainCapture Capture => (IGpuSwapchainCapture)inner;

    public void WaitForIdle()
    {
        WaitForIdleCalls++;
        inner.WaitForIdle();
    }

    public void Submit(IGpuCommandList commands) => inner.Submit(commands);
    public void Submit(IGpuCommandList commands, IGpuFence fence) => inner.Submit(commands, fence);
    public void Submit(IGpuCommandList commands, ReadOnlySpan<IGpuFence> fences) => inner.Submit(commands, fences);
    public bool TryReadBuffer(IGpuBuffer staging, IGpuFence completion, uint offset, Span<byte> destination) =>
        inner.TryReadBuffer(staging, completion, offset, destination);
    public void UpdateBuffer<T>(IGpuBuffer buffer, uint offset, ReadOnlySpan<T> values) where T : unmanaged =>
        inner.UpdateBuffer(buffer, offset, values);
    public void UpdateBuffer<T>(IGpuBuffer buffer, uint offset, T[] values) where T : unmanaged =>
        inner.UpdateBuffer(buffer, offset, values);
    public void UpdateBuffer<T>(IGpuBuffer buffer, uint offset, in T value) where T : unmanaged =>
        inner.UpdateBuffer(buffer, offset, in value);
    public void UpdateTexture(IGpuTexture texture, byte[] values, uint x, uint y, uint width, uint height) =>
        inner.UpdateTexture(texture, values, x, y, width, height);
    public void UpdateTexture(IGpuTexture texture, byte[] values, uint x, uint y, uint width, uint height, uint mip, uint layer) =>
        inner.UpdateTexture(texture, values, x, y, width, height, mip, layer);
    public MappedData Map(IGpuTexture texture, GpuMapMode mode) => inner.Map(texture, mode);
    public MappedData Map(IGpuBuffer buffer, GpuMapMode mode) => inner.Map(buffer, mode);
    public MappedData MapForRead(IGpuTexture staging, IGpuFence fence) => ((IGpuFencedReadback)inner).MapForRead(staging, fence);
    public void Unmap(IGpuTexture texture) => inner.Unmap(texture);
    public void Unmap(IGpuBuffer buffer) => inner.Unmap(buffer);
    public void ResizeSwapchain(uint width, uint height) => inner.ResizeSwapchain(width, height);
    public void Present() => inner.Present();
    public void CopySwapchainColor(IGpuCommandList commands, IGpuTexture destination) => Capture.CopySwapchainColor(commands, destination);
    public void Dispose() => inner.Dispose();
}
