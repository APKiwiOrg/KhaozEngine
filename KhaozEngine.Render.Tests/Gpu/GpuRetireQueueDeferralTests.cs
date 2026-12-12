using System;
using KhaozEngine.Gpu;
using KhaozEngine.Tests.Gpu.Performance;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class GpuRetireQueueDeferralTests
{
    [Fact]
    public void Custom_cap_valve_recycles_the_held_fences_without_allocating_during_release()
    {
        const int cap = 22;
        using var device = new GpuPerfTimestampTestDevice();
        using var queue = GpuRetireQueue.Create(device, maxSealedBatches: cap);
        long releaseStart = -1;
        queue.Retire(new Resource(() => releaseStart = GC.GetAllocatedBytesForCurrentThread()));
        queue.BeginFrame();
        for (int batch = 1; batch < cap; batch++)
        {
            queue.Retire(new Resource());
            queue.BeginFrame();
        }
        Assert.Equal(cap, queue.SealedBatchCount);
        Assert.Equal(0, queue.ValveDrains);

        queue.Retire(new Resource());
        queue.BeginFrame();
        long releaseEnd = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(1, queue.ValveDrains);
        Assert.Equal(0, queue.PendingCount);
        Assert.Equal(0L, releaseEnd - releaseStart);
    }

    // #1765. Shared retirement must keep the standard host running when its completion pool is full.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deferred_tail_waits_for_a_later_submitted_fence_even_after_abandon(bool abandon)
    {
        using var device = new GpuPerfTimestampTestDevice();
        using var queue = GpuRetireQueue.Create(device);
        using var host = new GpuFrameSubmission(device, retainedFrames: 1);
        using var commands = device.Factory.CreateCommandList();
        var first = new Resource(); var tail = new Resource(); var later = new Resource();
        host.Begin(); queue.Retire(first); queue.BeginFrame(host); host.Submit(commands);
        host.Begin(); queue.Retire(tail); queue.BeginFrame(host);
        Assert.Equal(1, queue.SharedSealDeferrals);
        Assert.Equal(2, queue.PendingCount);
        Assert.Equal(0, first.Disposals); Assert.Equal(0, tail.Disposals);
        if (abandon) host.Abandon(); else host.Submit(commands);
        device.Fences[0].Signaled = true;
        host.Begin(); queue.Retire(later); queue.BeginFrame(host);
        Assert.Equal(1, first.Disposals);
        Assert.Equal(0, tail.Disposals); Assert.Equal(0, later.Disposals);
        host.Submit(commands);
        Assert.Equal(0, tail.Disposals);
        device.Fences[0].Signaled = true;
        host.Begin(); queue.BeginFrame(host); host.Abandon();
        Assert.Equal(1, tail.Disposals); Assert.Equal(1, later.Disposals);
        Assert.Equal(0, queue.PendingCount); Assert.Equal(0, queue.ValveDrains);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Sustained_deferral_is_bounded_by_one_permitted_drain(bool consumerFull, bool tailThrows)
    {
        using var device = new GpuPerfTimestampTestDevice();
        using var queue = GpuRetireQueue.Create(device, maxSealedBatches: 2);
        using var host = new GpuFrameSubmission(device, retainedFrames: 1, consumerCapacity: 1);
        using var commands = device.Factory.CreateCommandList();
        var first = new Resource(); var child = new Resource();
        var failure = new InvalidOperationException();
        var tail = new Resource(() => { queue.Retire(child); if (tailThrows) throw failure; });
        host.Begin();
        if (consumerFull) Assert.True(host.TryRetain(new OccupiedConsumer(), out _));
        queue.Retire(first); queue.BeginFrame(host); host.Submit(commands);
        host.Begin(); queue.Retire(tail); queue.BeginFrame(host); host.Submit(commands);
        Assert.Equal(0, first.Disposals); Assert.Equal(0, tail.Disposals);
        host.Begin();
        // #1760: a throwing disposal in the drained holding is reported only after the whole holding,
        // including the child it retired, has been released.
        Exception? thrown = Record.Exception(() => queue.BeginFrame(host));
        if (tailThrows) Assert.Same(failure, Assert.IsType<InvalidOperationException>(thrown));
        else Assert.Null(thrown);
        Assert.Equal(1, queue.ValveDrains); Assert.Equal(1, device.Waits);
        Assert.Equal(1, first.Disposals); Assert.Equal(1, tail.Disposals);
        Assert.Equal(1, child.Disposals);
        Assert.Equal(0, queue.PendingCount);
        Assert.NotEmpty(device.Fences);
        Assert.All(device.Fences, f => { Assert.Equal(0, f.ResetCalls); Assert.Equal(0, f.DisposeCalls); });
        host.Abandon();
    }

    [Fact]
    public void A_failed_disposal_at_a_submission_boundary_still_seals_that_boundary_s_retirements()
    {
        // #1760: the boundary reports a failed disposal only after sealing what was retired before it, so the
        // fresh resource rides this frame's completion fence instead of waiting unsealed.
        using var device = new GpuPerfTimestampTestDevice();
        using var queue = GpuRetireQueue.Create(device, maxSealedBatches: 2);
        using var host = new GpuFrameSubmission(device, retainedFrames: 2);
        using var commands = device.Factory.CreateCommandList();
        var failure = new InvalidOperationException();
        var throwing = new Resource(() => throw failure);
        var fresh = new Resource();
        host.Begin(); queue.Retire(throwing); queue.BeginFrame(host); host.Submit(commands);
        host.Begin();
        // The GPU finishes frame 1 while frame 2 records, so the queue's own boundary frees that batch.
        device.Fences[0].Signaled = true;
        queue.Retire(fresh);
        Exception? thrown = Record.Exception(() => queue.BeginFrame(host));

        Assert.Same(failure, Assert.IsType<InvalidOperationException>(thrown));
        Assert.Equal(1, throwing.Disposals);
        Assert.Equal(0, fresh.Disposals);
        Assert.Equal(1, queue.PendingCount);
        Assert.Equal(1, queue.SealedBatchCount);
        host.Submit(commands);
    }

    [Fact]
    public void Frame_count_only_policy_never_drains_for_shared_deferrals()
    {
        using var device = new GpuPerfTimestampTestDevice();
        using var queue = GpuRetireQueue.CreateFrameCounted(device, frameDelay: 1);
        using var host = new GpuFrameSubmission(device, retainedFrames: 1);
        using var commands = device.Factory.CreateCommandList();
        var first = new Resource(); var tail = new Resource();
        host.Begin(); queue.Retire(first); queue.BeginFrame(host); host.Submit(commands);
        for (int i = 0; i <= queue.MaxSealedBatches; i++)
        {
            host.Begin();
            if (i == 0) queue.Retire(tail);
            queue.BeginFrame(host); host.Submit(commands);
        }
        Assert.Equal(queue.MaxSealedBatches + 1, queue.SharedSealDeferrals);
        Assert.Equal(0, device.Waits); Assert.Equal(0, queue.ValveDrains);
        Assert.Equal(0, first.Disposals); Assert.Equal(0, tail.Disposals);
        device.Fences[0].Signaled = true;
        host.Begin(); queue.BeginFrame(host); host.Submit(commands);
        Assert.Equal(1, first.Disposals); Assert.Equal(0, tail.Disposals);
        device.Fences[0].Signaled = true;
        host.Begin(); queue.BeginFrame(host); host.Abandon();
        Assert.Equal(1, tail.Disposals);
    }

    sealed class Resource(Action? release = null) : IDisposable
    {
        internal int Disposals;
        public void Dispose() { Disposals++; release?.Invoke(); }
    }

    sealed class OccupiedConsumer : IGpuFrameCompletionConsumer
    {
        public bool HasPending(IGpuFence completion) => false;
        public void DiscardUnsubmitted(IGpuFence completion) { }
        public void ReleaseCompleted(IGpuFence completion) { }
    }
}
