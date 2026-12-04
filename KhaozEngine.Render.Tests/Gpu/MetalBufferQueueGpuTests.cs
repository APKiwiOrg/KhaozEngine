using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class MetalBufferQueueGpuTests
{
    [GpuFact]
    public async Task A_later_begin_can_submit_first_and_a_reused_fence_covers_the_new_copy()
    {
        if (Environment.GetEnvironmentVariable("KE_GRAPHICS_BACKEND") != "metal-native") return;

        using var context = GpuDeviceContext.CreateHeadless();
        var device = context.GpuDevice;
        using var source = device.Factory.CreateBuffer(new(8, GpuBufferUsage.VertexBuffer));
        using var staging = device.Factory.CreateBuffer(new(8, GpuBufferUsage.Staging));
        using var earlier = device.Factory.CreateCommandList();
        using var later = device.Factory.CreateCommandList();
        using var fence = device.Factory.CreateFence();
        const uint initial = 0xa05469f1;
        const uint changed = 0x3e8815fa;
        device.UpdateBuffer(source, 0, initial);

        earlier.Begin();
        await Task.Run(() =>
        {
            later.Begin();
            later.CopyBuffer(source, 0, staging, 0, sizeof(uint));
            later.End();
        });
        earlier.UpdateBuffer(source, 0, changed);
        earlier.CopyBuffer(source, 0, staging, sizeof(uint), sizeof(uint));
        earlier.End();

        device.Submit(later, fence);
        fence.Reset();
        byte[] read = [0xa5, 0xa5, 0xa5, 0xa5, 0xa5, 0xa5, 0xa5, 0xa5];
        Assert.False(fence.Signaled);
        Assert.False(device.TryReadBuffer(staging, fence, 0, read));
        Assert.Equal(0xa5a5a5a5a5a5a5a5UL, MemoryMarshal.Read<ulong>(read));

        device.Submit(earlier, fence);
        device.WaitForIdle();
        Assert.True(device.Capabilities.SupportsCompletionFences);
        Assert.True(fence.Signaled);
        Assert.True(device.TryReadBuffer(staging, fence, 0, read));
        Assert.Equal(initial, MemoryMarshal.Read<uint>(read));
        Assert.Equal(changed, MemoryMarshal.Read<uint>(read.AsSpan(sizeof(uint))));
    }

    [GpuFact]
    public void Buffer_readback_ring_preserves_the_payload_tag_and_unwritten_tail()
    {
        if (Environment.GetEnvironmentVariable("KE_GRAPHICS_BACKEND") != "metal-native") return;

        using var context = GpuDeviceContext.CreateHeadless();
        var device = context.GpuDevice;
        using var ring = new GpuBufferReadbackRing(device, 1, 8);
        using var source = device.Factory.CreateBuffer(new(8, GpuBufferUsage.VertexBuffer));
        using var commands = device.Factory.CreateCommandList();
        using var completion = device.Factory.CreateFence();
        device.UpdateBuffer(source, 4, 0x867023acu);

        commands.Begin();
        Assert.True(ring.TryRecord(commands, source, 4, sizeof(uint), 57, completion));
        commands.End();
        byte[] result = [0xa5, 0xa5, 0xa5, 0xa5, 0xa5, 0xa5, 0xa5, 0xa5];
        Assert.False(ring.TryRead(result, out _, out _));
        Assert.Equal(0xa5a5a5a5a5a5a5a5UL, MemoryMarshal.Read<ulong>(result));

        device.Submit(commands, completion);
        device.WaitForIdle();
        Assert.True(ring.TryRead(result, out ulong tag, out uint written));
        Assert.Equal((57UL, (uint)sizeof(uint)), (tag, written));
        Assert.Equal(0x867023acu, MemoryMarshal.Read<uint>(result));
        Assert.Equal(0xa5a5a5a5u, MemoryMarshal.Read<uint>(result.AsSpan(sizeof(uint))));
    }

    [MetalCandidateFact]
    public async Task A_fence_stays_pending_during_healthy_device_disposal()
    {
        using var context = GpuDeviceContext.CreateHeadless();
        var device = Assert.IsType<CppMetalDevice>(context.GpuDevice);
        using var fence = device.Factory.CreateFence();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closing = Task.Run(() => device.Dispose(() =>
        {
            entered.SetResult();
            release.Wait();
        }));

        bool duringTeardown;
        try
        {
            await await Task.WhenAny(entered.Task, closing);
            Assert.Throws<ObjectDisposedException>(() => device.Factory.CreateFence());
            duringTeardown = fence.Signaled;
        }
        finally
        {
            release.Set();
            await closing;
        }

        Assert.False(duringTeardown);
        Assert.True(fence.Signaled);
    }

    [GpuFact]
    public void Device_teardown_allows_late_disposal_of_submitted_and_abandoned_children()
    {
        if (Environment.GetEnvironmentVariable("KE_GRAPHICS_BACKEND") != "metal-native") return;

        using var context = GpuDeviceContext.CreateHeadless();
        var device = context.GpuDevice;
        using var submitted = device.Factory.CreateCommandList();
        using var abandoned = device.Factory.CreateCommandList();
        using var buffer = device.Factory.CreateBuffer(new(4, GpuBufferUsage.Staging));
        using var fence = device.Factory.CreateFence();

        submitted.Begin();
        submitted.UpdateBuffer(buffer, 0, 42u);
        submitted.End();
        device.Submit(submitted, fence);
        abandoned.Begin();
        abandoned.UpdateBuffer(buffer, 0, 57u);
        abandoned.End();

        device.Dispose();
        device.Dispose();
        device.WaitForIdle();
        Assert.True(fence.Signaled);
    }
}
