using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.D3D11.Internal;
using KhaozEngine.Gpu.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class BundledComputeGpuTests
{
    const int GroupWidth = 16;
    const int GroupHeight = 4;
    const int GroupDepth = 2;
    const int Groups = 2;
    const int Width = GroupWidth * Groups;
    const int Height = GroupHeight * Groups;
    const int Layers = GroupDepth * Groups;
    const GpuPixelFormat Format = GpuPixelFormat.R16G16B16A16Float;

    static GpuComputeProgram Program()
        => GpuShaderBundle.FromAssembly(typeof(BundledComputeGpuTests).Assembly).GetCompute("shared-scratch");

    [Fact]
    public void Embedded_spirv_synchronizes_workgroup_execution_and_shared_memory()
        => Assert.True(HasSpirvWorkgroupBarrier(Program().Compute.Spirv.Span),
            "Expected OpControlBarrier with Workgroup execution and memory scopes and AcquireRelease WorkgroupMemory semantics.");

    [Fact]
    public void Embedded_msl_synchronizes_workgroup_execution_and_shared_memory()
        => Assert.Matches(@"\bthreadgroup_barrier\s*\(\s*(?:metal::)?mem_flags::mem_threadgroup\s*\)\s*;",
            Program().Compute.Msl);

    [GpuFact]
    public void ComputeOffsetRebindsOnlyItsDeclaredUniformWindow()
    {
        using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
        IGpuDevice device = gpu.GpuDevice;
        IGpuResourceFactory factory = device.Factory;
        var program = GpuShaderBundle.FromAssembly(typeof(BundledComputeGpuTests).Assembly).GetCompute("compute-offset");
        using var shader = factory.CreateComputeShader(program);
        using var layout = factory.CreateResourceLayout(new(
            new("Fixed", GpuResourceKind.UniformBuffer, GpuShaderStages.Compute),
            new("Window", GpuResourceKind.UniformBuffer, GpuShaderStages.Compute, dynamic: true),
            new("Output", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute)));
        using var pipeline = factory.CreateComputePipeline(new(shader, layout));
        const uint alignment = 256;
        const uint windowBytes = 16;
        using var parameters = factory.CreateBuffer(new(3 * alignment, GpuBufferUsage.UniformBuffer));
        device.UpdateBuffer(parameters, 0, 13u);
        device.UpdateBuffer(parameters, alignment, 5u);
        device.UpdateBuffer(parameters, 2 * alignment, 17u);
        using var output = factory.CreateBuffer(new(sizeof(uint), GpuBufferUsage.StructuredBufferReadWrite, sizeof(uint)));
        using var set = factory.CreateResourceSet(new(layout,
            new GpuBufferRange(parameters, 0, windowBytes), new GpuBufferRange(parameters, alignment, windowBytes), output));
        using var commands = factory.CreateCommandList();
        using var staging = factory.CreateBuffer(new(2 * sizeof(uint), GpuBufferUsage.Staging));
        using var completion = factory.CreateFence();

        commands.Begin();
        commands.SetComputePipeline(pipeline);
        commands.SetComputeResourceSet(0, set);
        commands.Dispatch(1, 1, 1);
        commands.CopyBuffer(output, 0, staging, 0, sizeof(uint));
        commands.SetComputeResourceSet(0, set, alignment);
        commands.Dispatch(1, 1, 1);
        commands.CopyBuffer(output, 0, staging, sizeof(uint), sizeof(uint));
        commands.End();
        device.Submit(commands, completion);
        device.WaitForIdle();

        Span<uint> words = stackalloc uint[2];
        Assert.True(device.TryReadBuffer(staging, completion, 0, MemoryMarshal.AsBytes(words)));
        Assert.Equal(18u, words[0]);
        Assert.Equal(30u, words[1]);
    }

    [GpuTheory]
    [InlineData(1, 2, 22u, 23u)]
    [InlineData(2, 0, 22u, 32u)]
    [InlineData(2, 1, 32u, 32u)]
    public void DependentStorageDispatchesPreserveEarlierReadsAndWrites(int source, int target,
        uint expectedFirstOutput, uint expectedSecondOutput)
    {
        using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
        IGpuDevice device = gpu.GpuDevice;
        IGpuResourceFactory factory = device.Factory;
        var program = GpuShaderBundle.FromAssembly(typeof(BundledComputeGpuTests).Assembly).GetCompute("compute-storage");
        using var shader = factory.CreateComputeShader(program);
        using var layout = factory.CreateResourceLayout(new(
            new("Input", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Compute),
            new("Output", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute)));
        using var pipeline = factory.CreateComputePipeline(new(shader, layout));
        var description = new GpuBufferDescription(sizeof(uint), GpuBufferUsage.StructuredBufferReadOnly |
            GpuBufferUsage.StructuredBufferReadWrite, sizeof(uint));
        using var first = factory.CreateBuffer(description);
        using var intermediate = factory.CreateBuffer(description);
        using var last = factory.CreateBuffer(description);
        IGpuBuffer[] buffers = [first, intermediate, last];
        device.UpdateBuffer(first, 0, 21u);
        device.UpdateBuffer(last, 0, 31u);
        using var initial = factory.CreateResourceSet(new(layout, first, intermediate));
        using var next = factory.CreateResourceSet(new(layout, buffers[source], buffers[target]));
        using var commands = factory.CreateCommandList();
        using var staging = factory.CreateBuffer(new(2 * sizeof(uint), GpuBufferUsage.Staging));
        using var completion = factory.CreateFence();

        commands.Begin();
        commands.SetComputePipeline(pipeline);
        commands.SetComputeResourceSet(0, initial);
        commands.Dispatch(1, 1, 1);
        commands.SetComputeResourceSet(0, next);
        commands.Dispatch(1, 1, 1);
        commands.CopyBuffer(intermediate, 0, staging, 0, sizeof(uint));
        commands.CopyBuffer(buffers[target], 0, staging, sizeof(uint), sizeof(uint));
        commands.End();
        device.Submit(commands, completion);
        device.WaitForIdle();

        Span<uint> words = stackalloc uint[2];
        Assert.True(device.TryReadBuffer(staging, completion, 0, MemoryMarshal.AsBytes(words)));
        Assert.Equal(expectedFirstOutput, words[0]);
        Assert.Equal(expectedSecondOutput, words[1]);
    }

    [GpuFact]
    public void Shared_scratch_writes_four_channels_to_every_layer_of_a_store_only_rgba16f_array()
    {
        using GpuDeviceContext gpu = GpuDeviceContext.CreateHeadless();
        IGpuDevice device = gpu.GpuDevice;
        IGpuResourceFactory factory = device.Factory;
        using IGpuComputeShader shader = factory.CreateComputeShader(Program());
        Assert.Equal(((uint)GroupWidth, (uint)GroupHeight, (uint)GroupDepth),
            (shader.ThreadGroupSizeX, shader.ThreadGroupSizeY, shader.ThreadGroupSizeZ));
        if (OperatingSystem.IsWindows() && device.Backend == GpuBackendKind.Direct3D11Native)
        {
            var d3d11 = Assert.IsType<D3D11ComputeShader>(shader);
            string listing = D3D11FxcValidationTests.Disassemble(d3d11.Bytecode.Span);
            Assert.Contains("store_uav_typed", listing);
            Assert.DoesNotContain("ld_uav_typed", listing);
            Assert.Matches(@"(?m)^[ \t]*(?:\d+:[ \t]*)?sync(?:_u(?:group|global))?_g_t\b", listing);
        }

        using IGpuTexture output = factory.CreateTexture(GpuTextureDescription.Texture2DArray(
            Width, Height, Format, GpuTextureUsage.Storage, Layers, mipLevels: 1));
        using IGpuResourceLayout layout = factory.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("Output", GpuResourceKind.TextureReadWrite, GpuShaderStages.Compute)));
        using IGpuResourceSet set = factory.CreateResourceSet(new GpuResourceSetDescription(layout, output));
        using IGpuComputePipeline pipeline = factory.CreateComputePipeline(new GpuComputePipelineDescription(shader, layout));
        using IGpuCommandList commands = factory.CreateCommandList();
        commands.Begin();
        commands.SetComputePipeline(pipeline);
        commands.SetComputeResourceSet(0, set);
        commands.Dispatch(Groups, Groups, Groups);
        commands.End();
        device.Submit(commands);

        using IGpuTexture staging = factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height, Format, GpuTextureUsage.Staging));
        using IGpuCommandList copy = factory.CreateCommandList();
        for (uint layer = 0; layer < Layers; layer++)
        {
            copy.Begin();
            copy.CopyTextureSubresource(output, 0, layer, staging, Width, Height);
            copy.End();
            device.Submit(copy);
            device.WaitForIdle();
            RequireLayer(device, staging, (int)layer);
        }
    }

    static void RequireLayer(IGpuDevice device, IGpuTexture staging, int layer)
    {
        var row = new byte[Width * 4 * sizeof(ushort)];
        MappedData map = device.Map(staging, GpuMapMode.Read);
        try
        {
            int peerZ = MirrorWithinGroup(layer, GroupDepth);
            for (int y = 0; y < Height; y++)
            {
                Marshal.Copy(IntPtr.Add(map.Data, checked((int)(y * map.RowPitch))), row, 0, row.Length);
                ReadOnlySpan<Half> channels = MemoryMarshal.Cast<byte, Half>(row);
                int peerY = MirrorWithinGroup(y, GroupHeight);
                for (int x = 0; x < Width; x++)
                {
                    int peerX = MirrorWithinGroup(x, GroupWidth);
                    int peerLane = peerX % GroupWidth + GroupWidth * (peerY % GroupHeight + GroupHeight * (peerZ % GroupDepth));
                    var expected = new Vector4(3 * peerLane + 61, 2 * (peerX + 1), peerY + 9, peerZ + 45);
                    int channel = x * 4;
                    var actual = new Vector4((float)channels[channel], (float)channels[channel + 1],
                        (float)channels[channel + 2], (float)channels[channel + 3]);
                    Assert.True(actual == expected, $"{device.Backend} texel ({x}, {y}, {layer}): expected {expected}, got {actual}.");
                }
            }
        }
        finally
        {
            device.Unmap(staging);
        }
    }

    static int MirrorWithinGroup(int coordinate, int size) => coordinate / size * size + (size - 1 - coordinate % size);

    static bool HasSpirvWorkgroupBarrier(ReadOnlySpan<byte> code)
    {
        const uint OpConstant = 43;
        const uint OpControlBarrier = 224;
        const uint WorkgroupScope = 2;
        const uint AcquireRelease = 0x8;
        const uint WorkgroupMemory = 0x100;
        const uint RequiredSemantics = AcquireRelease | WorkgroupMemory;
        var constants = new Dictionary<uint, uint>();
        var instructions = new SpirvLocalSize.Instructions(code, "shared-scratch");
        while (instructions.MoveNext())
        {
            var words = instructions.Current;
            if (words.Length != 4) continue;
            if (instructions.Opcode == OpConstant) constants.Add(words[2], words[3]);
            if (instructions.Opcode == OpControlBarrier
                && constants.GetValueOrDefault(words[1]) == WorkgroupScope
                && constants.GetValueOrDefault(words[2]) == WorkgroupScope
                && (constants.GetValueOrDefault(words[3]) & RequiredSemantics) == RequiredSemantics)
                return true;
        }
        return false;
    }
}
