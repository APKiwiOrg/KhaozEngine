using System;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.Cpp;
using KhaozEngine.Gpu.Metal.Internal.ObjC;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed partial class MetalCandidateWindowFrameGpuTests
{
    [MetalWindowFixtureFact]
    public Task CountersMatchTheControlOverTheSameFrames() => Run("counters");

    [SupportedOSPlatform("macos")]
    static void VerifyCounters(MetalWindowFrameFixture host)
    {
        using (var candidate = (CppMetalDevice)new CppMetalProvider().CreateHeadless().Device)
        using (var control = (MetalGpuDevice)new MetalBackendProvider().CreateHeadless().Device)
        {
            var actual = DeferUniformWrites(candidate, commands =>
            {
                var hold = host.HoldCommands(candidate, commands);
                commands.End();
                return hold;
            });
            var expected = DeferUniformWrites(control, commands =>
            {
                commands.End();
                var hold = new MetalCompletionHold(control);
                hold.EncodeWait(((MetalCommandList)commands).SealedCommandBuffer);
                return hold;
            });
            (long, long)[] deferred = [(0, 0), (2, 2), (2, 1), (2, 0)];
            Assert.Equal(deferred, actual);
            Assert.Equal(deferred, expected);
        }

        var layer = CAMetalLayer.New();
        Assert.False(layer.IsNull);
        // The device owns the layer from here.
        using var windowedControl = MetalGpuDevice.CreateForHost(
            new MetalSwapchainHost(layer, new(MetalWindowFrameFixture.Width, MetalWindowFrameFixture.Height)), false).Device;
        using var windowed = host.Open(vsync: false);
        (long, long, bool)[] frames = [(0, 0, false), (1, 1, true), (2, 2, true), (3, 3, true)];
        Assert.Equal(frames, DrawFrames(windowedControl));
        Assert.Equal(frames, DrawFrames(windowed));
    }

    // Both writes land while the first submission still holds the other segment, so each leaves exactly one patch waiting.
    static (long Deferred, long Outstanding)[] DeferUniformWrites(IGpuDevice device, Func<IGpuCommandList, IDisposable> endHeld)
    {
        using var uniform = device.Factory.CreateBuffer(new(256, GpuBufferUsage.UniformBuffer));
        using var released = device.Factory.CreateBuffer(new(256, GpuBufferUsage.UniformBuffer));
        using var target = device.Factory.CreateBuffer(new(256, GpuBufferUsage.StructuredBufferReadOnly, 16));
        using var commands = device.Factory.CreateCommandList();
        Assert.True(device.Counters.HasValue);
        var before = Read();
        commands.Begin();
        commands.UpdateBuffer(uniform, 0, 1u);
        commands.CopyBuffer(uniform, 0, target, 0, sizeof(uint));
        commands.CopyBuffer(released, 0, target, 16, sizeof(uint));
        using var next = device.Factory.CreateCommandList();
        (long, long) queued, dropped;
        using (endHeld(commands))
        {
            device.Submit(commands);
            next.Begin();
            device.UpdateBuffer(uniform, 0, 2u);
            device.UpdateBuffer(released, 0, 2u);
            queued = Read();
            released.Dispose();
            dropped = Read();
        }
        next.End();
        device.Submit(next);
        device.WaitForIdle();
        commands.Begin();
        commands.End();
        var replayed = Read();
        var counters = device.Counters;
        Assert.Equal((0L, 0L, 0L), (counters.FramesBegun, counters.AcquireWaitCount, counters.BackpressureStallCount));
        device.Submit(commands);
        device.WaitForIdle();
        return [before, queued, dropped, replayed];

        (long, long) Read() => (device.Counters.OffTimelineDeferred, device.Counters.OffTimelineOutstanding);
    }

    static (long Frames, long Acquires, bool Timed)[] DrawFrames(IGpuDevice device)
    {
        var rows = new (long, long, bool)[4];
        using var commands = device.Factory.CreateCommandList();
        for (int frame = 0; frame < rows.Length; frame++)
        {
            var counters = device.Counters;
            rows[frame] = (counters.FramesBegun, counters.AcquireWaitCount, counters.AcquireWaitMs > 0);
            commands.Begin();
            commands.SetFramebuffer(device.SwapchainFramebuffer!);
            commands.ClearColorTarget(0, Color.White);
            commands.SetFramebuffer(device.SwapchainFramebuffer!);
            commands.End();
            device.Submit(commands);
            device.Present();
        }
        return rows;
    }
}
