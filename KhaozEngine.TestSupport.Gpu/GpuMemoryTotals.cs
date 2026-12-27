using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

/// <summary>What a device's memory report counts, relative to the report before the first resource.</summary>
internal readonly record struct GpuMemoryTotals(ulong Buffers, ulong Textures, ulong Capacity, ulong Resources)
{
    const uint LargeBuffer = 64 * 1024 * 1024;

    /// <summary>Creates one resource of each accounting kind, frees them all and returns the totals after each step.</summary>
    internal static GpuMemoryTotals[] Follow(IGpuDevice device)
    {
        Func<IGpuResourceFactory, IDisposable>[] creations =
        [
            factory => factory.CreateBuffer(new(100, GpuBufferUsage.VertexBuffer)),
            factory => factory.CreateBuffer(new(100, GpuBufferUsage.UniformBuffer)),
            factory => factory.CreateBuffer(new(LargeBuffer, GpuBufferUsage.Staging)),
            factory => factory.CreateTexture(new(13, 7, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Sampled, 3)),
            factory => factory.CreateTexture(new(13, 7, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging)),
            factory => factory.CreateTexture(new(16, 16, GpuPixelFormat.D32FloatS8UInt, GpuTextureUsage.DepthStencil)),
            factory => factory.CreateTexture(new(8, 8, GpuPixelFormat.R16G16B16A16Float,
                GpuTextureUsage.Sampled | GpuTextureUsage.Cubemap)),
            factory => factory.CreateTexture(new(16, 8, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget,
                sampleCount: 4)),
        ];
        device.WaitForIdle();
        var start = Read(device, out ulong peak, out ulong committed);
        ulong? allocations = Allocations(device);
        var rows = new List<GpuMemoryTotals>();
        var owned = new Stack<IDisposable>();
        ulong grown = 0;
        foreach (var create in creations)
        {
            owned.Push(create(device.Factory));
            rows.Add(Read(device, out peak, out grown) - start);
        }
        var full = Read(device, out peak, out _);
        Assert.Equal(full.Buffers + full.Textures, peak);
        // Metal's number covers every device of the process, so only the live buffer itself is certain there.
        ulong before = device.Backend == GpuBackendKind.MetalNative ? 0 : committed;
        Assert.True(grown >= before + LargeBuffer);
        // The large buffer alone needs an allocation that was not there before.
        if (allocations is not null) Assert.True(Allocations(device) > allocations);

        while (owned.TryPop(out var resource)) resource.Dispose();
        device.WaitForIdle();
        rows.Add(Read(device, out var kept, out ulong left) - start);
        Assert.Equal(default, rows[^1]);
        Assert.Equal(peak, kept);
        // The Metal driver keeps memory of its own, so its number never falls to the payload.
        if (device.Backend == GpuBackendKind.MetalNative) Assert.True(left > start.Buffers + start.Textures);

        // Two small buffers share an allocation, so the second one is a resource more and no allocation more.
        using IDisposable first = creations[0](device.Factory);
        allocations = Allocations(device);
        using IDisposable second = creations[0](device.Factory);
        Assert.Equal(allocations, Allocations(device));
        return [.. rows];
    }

    internal static void AssertInvalid(IGpuDevice device)
    {
        var snapshot = Report(device);
        GpuDiagnosticMetric[] counted = [snapshot.LogicalBufferBytes, snapshot.LogicalTextureBytes,
            snapshot.StagingCapacityBytes, snapshot.PeakLogicalPayloadBytes, snapshot.LiveResourceCount, snapshot.CommittedBytes];
        if (device.Backend == GpuBackendKind.VulkanNative) counted = [.. counted, snapshot.LiveAllocationCount];
        Assert.All(counted, metric =>
        {
            Assert.Null(metric.Value);
            Assert.Equal(GpuDiagnosticStatus.Invalid, metric.Status);
            Assert.False(string.IsNullOrEmpty(metric.Reason));
        });
    }

    static GpuMemoryTotals Read(IGpuDevice device, out ulong peak, out ulong committed)
    {
        var snapshot = Report(device);
        peak = Value(snapshot.PeakLogicalPayloadBytes);
        committed = Value(snapshot.CommittedBytes);
        return new(Value(snapshot.LogicalBufferBytes), Value(snapshot.LogicalTextureBytes),
            Value(snapshot.StagingCapacityBytes), Value(snapshot.LiveResourceCount));
    }

    /// <summary>The live native allocations, or null where the device says that it has no such count.</summary>
    internal static ulong? Allocations(IGpuDevice device)
    {
        var metric = Report(device).LiveAllocationCount;
        if (device.Backend == GpuBackendKind.VulkanNative) return Value(metric);
        Assert.Null(metric.Value);
        Assert.Equal(GpuDiagnosticStatus.Unsupported, metric.Status);
        Assert.False(string.IsNullOrEmpty(metric.Reason));
        return null;
    }

    static GpuResourceMemorySnapshot Report(IGpuDevice device)
        => Assert.IsAssignableFrom<IGpuResourceMemoryDiagnostics>(device).ReadMemorySnapshot();

    static ulong Value(GpuDiagnosticMetric metric) => Assert.IsType<ulong>(metric.Value?.UInt64);

    public static GpuMemoryTotals operator -(GpuMemoryTotals left, GpuMemoryTotals right)
        => new(left.Buffers - right.Buffers, left.Textures - right.Textures, left.Capacity - right.Capacity,
            left.Resources - right.Resources);
}
