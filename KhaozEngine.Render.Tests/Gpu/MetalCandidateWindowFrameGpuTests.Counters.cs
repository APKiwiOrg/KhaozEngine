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
    public Task CountersFollowTheFramesAndTheDeferredWrites() => Run("counters");

    [SupportedOSPlatform("macos")]
    static void VerifyCounters(MetalWindowFrameFixture host)
    {
        using (var headless = (CppMetalDevice)new CppMetalProvider().CreateHeadless().Device)
            Assert.Equal([(0, 0), (2, 2), (2, 1), (2, 0)], DeferUniformWrites(headless, host));

        using var windowed = host.Open(vsync: false);
        Assert.Equal([(0, 0, false), (1, 1, true), (2, 2, true), (3, 3, true)], DrawFrames(windowed));
    }

    // Both writes land while the first submission still holds the other segment, so each leaves exactly one patch waiting.
    [SupportedOSPlatform("macos")]
    static (long Deferred, long Outstanding)[] DeferUniformWrites(CppMetalDevice device, MetalWindowFrameFixture host)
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
        using (host.HoldCommands(device, commands))
        {
            commands.End();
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
