using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class VulkanUniformFrameBoundaryGpuTests
{
    [GpuFact]
    public void HeadlessPresentOpensTheNextUniformSegmentForCompute()
    {
        using var context = GpuDeviceContext.CreateHeadless();
        IGpuDevice device = context.GpuDevice;
        if (device.Backend != GpuBackendKind.VulkanNative)
            return;

        IGpuResourceFactory factory = device.Factory;
        var program = GpuShaderBundle.FromAssembly(typeof(VulkanUniformFrameBoundaryGpuTests).Assembly).GetCompute("compute-offset");
        using var shader = factory.CreateComputeShader(program);
        using var layout = factory.CreateResourceLayout(new(
            new("Fixed", GpuResourceKind.UniformBuffer, GpuShaderStages.Compute),
            new("Window", GpuResourceKind.UniformBuffer, GpuShaderStages.Compute, dynamic: true),
            new("Output", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute)));
        using var pipeline = factory.CreateComputePipeline(new(shader, layout));
        using var uniform = factory.CreateBuffer(new(16, GpuBufferUsage.UniformBuffer));
        using var constant = factory.CreateBuffer(new(16, GpuBufferUsage.UniformBuffer));
        using var output = factory.CreateBuffer(new(sizeof(uint), GpuBufferUsage.StructuredBufferReadWrite, sizeof(uint)));
        using var readback = factory.CreateBuffer(new(sizeof(uint), GpuBufferUsage.Staging));
        using var set = factory.CreateResourceSet(new(layout, constant, uniform, output));
        using var commands = factory.CreateCommandList();
        using var completion = factory.CreateFence();
        device.UpdateBuffer(constant, 0, 0u);

        commands.Begin();
        commands.UpdateBuffer(uniform, 0, 11u);
        commands.End();
        device.Submit(commands);
        device.Present();

        commands.Begin();
        commands.SetComputePipeline(pipeline);
        commands.SetComputeResourceSet(0, set, 1);
        var opened = Assert.Throws<GpuDynamicBindingRangeException>(() => commands.Dispatch(1, 1, 1));
        Assert.Equal(GpuDynamicBindingRefusal.OffsetMisaligned, opened.Reason);
        Assert.True(opened.RingBase > 0);
        Assert.Equal(opened.SegmentStride, opened.RingBase);

        commands.UpdateBuffer(uniform, 0, 23u);
        var written = Assert.Throws<GpuDynamicBindingRangeException>(() => commands.Dispatch(1, 1, 1));
        Assert.Equal(GpuDynamicBindingRefusal.OffsetMisaligned, written.Reason);
        Assert.Equal(opened.RingBase, written.RingBase);

        commands.SetComputeResourceSet(0, set);
        commands.Dispatch(1, 1, 1);
        commands.CopyBuffer(output, 0, readback, 0, sizeof(uint));
        commands.End();
        device.Submit(commands, completion);
        device.WaitForIdle();

        Span<byte> bytes = stackalloc byte[sizeof(uint)];
        Assert.True(device.TryReadBuffer(readback, completion, 0, bytes));
        Assert.Equal(23u, MemoryMarshal.Read<uint>(bytes));
    }
}
