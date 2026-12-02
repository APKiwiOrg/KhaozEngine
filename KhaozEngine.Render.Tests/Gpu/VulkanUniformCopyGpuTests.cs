using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class VulkanUniformCopyGpuTests
{
    [GpuTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void UniformCopiesUseLogicalBytesAfterRotation(bool fromUniform)
    {
        using var context = GpuDeviceContext.CreateHeadless();
        IGpuDevice device = context.GpuDevice;
        if (device.Backend != GpuBackendKind.VulkanNative)
            return;

        IGpuResourceFactory factory = device.Factory;
        var program = GpuShaderBundle.FromAssembly(typeof(VulkanUniformCopyGpuTests).Assembly).GetCompute("compute-offset");
        using var shader = factory.CreateComputeShader(program);
        using var layout = factory.CreateResourceLayout(new(
            new("Fixed", GpuResourceKind.UniformBuffer, GpuShaderStages.Compute),
            new("Window", GpuResourceKind.UniformBuffer, GpuShaderStages.Compute, dynamic: true),
            new("Output", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute)));
        using var pipeline = factory.CreateComputePipeline(new(shader, layout));
        using var initial = factory.CreateBuffer(new(16, GpuBufferUsage.UniformBuffer));
        using var constant = factory.CreateBuffer(new(16, GpuBufferUsage.UniformBuffer));
        using var output = factory.CreateBuffer(new(sizeof(uint), GpuBufferUsage.StructuredBufferReadWrite, sizeof(uint)));
        using var transfer = factory.CreateBuffer(new(sizeof(uint), GpuBufferUsage.Staging));
        using var readback = factory.CreateBuffer(new(2 * sizeof(uint), GpuBufferUsage.Staging));
        using var set = factory.CreateResourceSet(new(layout, constant, initial, output));
        using var commands = factory.CreateCommandList();
        using var completion = factory.CreateFence();
        device.UpdateBuffer(constant, 0, 0u);
        device.UpdateBuffer(transfer, 0, 31u);

        commands.Begin();
        commands.UpdateBuffer(initial, 0, 11u);
        commands.End();
        device.Submit(commands);
        device.WaitForIdle();

        commands.Begin();
        commands.UpdateBuffer(initial, 0, 23u);
        if (fromUniform)
            commands.CopyBuffer(initial, 0, readback, 0, sizeof(uint));
        else
        {
            commands.CopyBuffer(transfer, 0, initial, 0, sizeof(uint));
            commands.SetComputePipeline(pipeline);
            commands.SetComputeResourceSet(0, set);
            commands.Dispatch(1, 1, 1);
            commands.CopyBuffer(output, 0, readback, 0, sizeof(uint));
            commands.CopyBuffer(initial, 0, readback, sizeof(uint), sizeof(uint));
        }
        commands.End();
        device.Submit(commands, completion);
        device.WaitForIdle();

        Span<byte> bytes = stackalloc byte[sizeof(uint)];
        Assert.True(device.TryReadBuffer(readback, completion, 0, bytes));
        Assert.Equal(fromUniform ? 11u : 23u, MemoryMarshal.Read<uint>(bytes));
        if (!fromUniform)
        {
            Assert.True(device.TryReadBuffer(readback, completion, sizeof(uint), bytes));
            Assert.Equal(31u, MemoryMarshal.Read<uint>(bytes));
        }
    }
}
