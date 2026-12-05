using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Primitives;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

[Collection("NativeDeviceLifecycle")]
public sealed class MetalComputeReviewGpuTests
{
    [GpuFact]
    public void StorageOnlyTextureSupportsReadModifyWrite()
    {
        if (!Available()) return;

        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        IGpuResourceFactory factory = device.Factory;
        using IGpuTexture storage = factory.CreateTexture(GpuTextureDescription.Texture2D(
            1, 1, GpuPixelFormat.R32Float, GpuTextureUsage.Storage));
        using IGpuTexture staging = factory.CreateTexture(GpuTextureDescription.Texture2D(
            1, 1, GpuPixelFormat.R32Float, GpuTextureUsage.Staging));
        device.UpdateTexture(storage, BitConverter.GetBytes(5f), 0, 0, 1, 1);

        const string entry = "updateTexel";
        var program = new GpuComputeProgram("storage-only-read-modify-write", "",
            new GpuShaderStageCode(entry, ReadOnlyMemory<byte>.Empty, """
                #include <metal_stdlib>
                using namespace metal;
                kernel void updateTexel(texture2d<float, access::read_write> value [[texture(0)]]) {
                    float4 previous = value.read(uint2(0));
                    value.write(previous + float4(3.0f), uint2(0));
                }
                """, ""),
            [new("value", 0, 0, GpuResourceKind.TextureReadWrite, 0, 0)], 1, 1, 1);
        using IGpuComputeShader shader = factory.CreateComputeShader(program);
        using IGpuResourceLayout layout = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("value", GpuResourceKind.TextureReadWrite, GpuShaderStages.Compute)));
        using IGpuResourceSet set = factory.CreateResourceSet(new(layout, storage));
        using IGpuComputePipeline pipeline = factory.CreateComputePipeline(new(shader, layout));
        using IGpuCommandList commands = factory.CreateCommandList();
        commands.Begin();
        commands.SetComputePipeline(pipeline);
        commands.SetComputeResourceSet(0, set);
        commands.Dispatch(1, 1, 1);
        commands.Dispatch(1, 1, 1);
        commands.CopyTexture(storage, staging);
        commands.End();
        device.Submit(commands);
        MappedData read = device.Map(staging, GpuMapMode.Read);
        try
        {
            Assert.Equal(11f, BitConverter.Int32BitsToSingle(Marshal.ReadInt32(read.Data)));
        }
        finally
        {
            device.Unmap(staging);
        }
    }

    [GpuFact]
    public void DispatchRefusesAnUnboundActiveSet()
        => CheckSetRefusal(incompatibleKind: null, GpuRecordingStateRefusal.ResourceSetNotBound);

    [GpuFact]
    public void DispatchRefusesAnIncompatibleActiveSet()
        => CheckSetRefusal(GpuResourceKind.StructuredBufferReadWrite, GpuRecordingStateRefusal.ResourceSetIncompatible);

    [GpuFact]
    public void DispatchReportsAnActiveSetInTheWrongArgumentSpace()
        => CheckSetRefusal(GpuResourceKind.Sampler, GpuRecordingStateRefusal.ResourceSetIncompatible);

    [GpuFact]
    public void DispatchNeedsOnlyTheSetsUsedByTheKernel()
    {
        if (!Available()) return;

        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        IGpuResourceFactory factory = device.Factory;
        var program = new GpuComputeProgram("inactive-compute-set", "",
            new GpuShaderStageCode("useSecondSet", ReadOnlyMemory<byte>.Empty, """
                #include <metal_stdlib>
                using namespace metal;
                kernel void useSecondSet(device uint& ignored [[buffer(0)]], device uint& output [[buffer(6)]]) {
                    output = 71;
                }
                """, ""),
            [new("ignored", 0, 0, GpuResourceKind.StructuredBufferReadWrite, 0, 0),
             new("output", 1, 0, GpuResourceKind.StructuredBufferReadWrite, 6, 1)],
            1, 1, 1);
        using IGpuComputeShader shader = factory.CreateComputeShader(program);
        using IGpuResourceLayout layout = StorageBufferLayout(factory, dynamic: false);
        using IGpuComputePipeline pipeline = factory.CreateComputePipeline(new(shader, layout, layout));
        using IGpuBuffer buffer = factory.CreateBuffer(new(4, GpuBufferUsage.StructuredBufferReadWrite, sizeof(uint)));
        using IGpuResourceSet set = factory.CreateResourceSet(new(layout, buffer));
        using IGpuCommandList commands = factory.CreateCommandList();

        commands.Begin();
        commands.SetComputePipeline(pipeline);
        commands.SetComputeResourceSet(1, set);
        commands.Dispatch(1, 1, 1);
        commands.End();
        device.Submit(commands);
        Assert.Equal(71u, GpuReadback.ReadBuffer<uint>(device, buffer, 1)[0]);
    }

    [GpuFact]
    public void MipGenerationConsumesTheBaseLevelClearOfItsOwnTexture()
    {
        if (!Available()) return;

        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        IGpuResourceFactory factory = device.Factory;
        using IGpuTexture mipped = factory.CreateTexture(new GpuTextureDescription(2, 2,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.GenerateMipmaps, mipLevels: 2));
        using IGpuTexture staging = factory.CreateTexture(GpuTextureDescription.Texture2D(
            1, 1, GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.Staging));
        using IGpuFramebuffer framebuffer = factory.CreateFramebuffer(null, mipped);
        device.UpdateTexture(mipped, new byte[16], 0, 0, 2, 2);
        using IGpuCommandList commands = factory.CreateCommandList();
        commands.Begin();
        commands.SetFramebuffer(framebuffer);
        commands.ClearColorTarget(0, new Color(1f, 0f, 0f, 1f));
        commands.GenerateMipmaps(mipped);
        commands.CopyTextureSubresource(mipped, 1, 0, staging, 0, 0, 1, 1);
        commands.End();
        device.Submit(commands);
        MappedData read = device.Map(staging, GpuMapMode.Read);
        try
        {
            var pixel = new byte[4];
            Marshal.Copy(read.Data, pixel, 0, pixel.Length);
            Assert.Equal(new byte[] { 255, 0, 0, 255 }, pixel);
        }
        finally
        {
            device.Unmap(staging);
        }
    }

    static void CheckSetRefusal(GpuResourceKind? incompatibleKind, GpuRecordingStateRefusal expected)
    {
        if (!Available()) return;

        using IGpuDevice device = MetalTestProvider.CreateHeadless();
        IGpuResourceFactory factory = device.Factory;
        using IGpuComputeShader shader = factory.CreateComputeShader(
            GpuShaderBundle.FromAssembly(typeof(MetalComputeReviewGpuTests).Assembly).GetCompute("metal-dispatch"));
        using IGpuResourceLayout pipelineLayout = StorageBufferLayout(factory, dynamic: true);
        using IGpuResourceLayout separateLayout = factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Data", incompatibleKind ?? GpuResourceKind.StructuredBufferReadWrite,
                GpuShaderStages.Compute)));
        using IGpuComputePipeline pipeline = factory.CreateComputePipeline(new(shader, pipelineLayout));
        using IGpuBuffer output = factory.CreateBuffer(new(64 * 4, GpuBufferUsage.StructuredBufferReadWrite, sizeof(uint)));
        using IGpuResourceSet matching = factory.CreateResourceSet(new(pipelineLayout, output));
        IGpuBindableResource wrongResource = incompatibleKind == GpuResourceKind.Sampler ? device.PointSampler : output;
        using IGpuResourceSet nonmatching = factory.CreateResourceSet(new(separateLayout, wrongResource));
        using IGpuCommandList commands = factory.CreateCommandList();

        commands.Begin();
        commands.SetComputePipeline(pipeline);
        if (incompatibleKind.HasValue) commands.SetComputeResourceSet(0, nonmatching);
        Exception? error = Record.Exception(() => commands.Dispatch(1, 1, 1));
        bool carriesMetalDetails = incompatibleKind == GpuResourceKind.Sampler && !MetalTestProvider.IsCandidate;
        var refusal = carriesMetalDetails
            ? Assert.IsAssignableFrom<GpuRecordingStateException>(error)
            : Assert.IsType<GpuRecordingStateException>(error);
        Assert.Equal(expected, refusal.Reason);
        Assert.Equal(nameof(IGpuCommandList.Dispatch), refusal.Command);
        Assert.Equal(GpuBackendKind.MetalNative, refusal.Backend);
        Assert.Equal(0u, refusal.Slot);
        if (carriesMetalDetails)
        {
            var metal = Assert.IsType<MetalBindRecordsStateException>(error);
            Assert.Equal(MetalBindRecordsRefusal.IndexSpaceMismatch, metal.Reason);
            Assert.Equal(0u, metal.Set);
            Assert.Equal(0, metal.Binding);
            Assert.Equal(GpuShaderStages.Compute, metal.Stage);
            Assert.Equal("buffer", metal.ExpectedSpace);
            Assert.Equal("sampler", metal.ActualSpace);
            Assert.Equal(0, metal.ArgumentIndex);
        }
        commands.SetComputeResourceSet(0, matching);
        commands.Dispatch(1, 1, 1);
        commands.End();
        device.Submit(commands);
        Assert.Equal(126u, GpuReadback.ReadBuffer<uint>(device, output, 64)[63]);
    }

    static IGpuResourceLayout StorageBufferLayout(IGpuResourceFactory factory, bool dynamic)
        => factory.CreateResourceLayout(new(
            new GpuResourceLayoutElement("Data", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute, dynamic)));

    static bool Available()
    {
        string? missing = KhaozEngineMetal.IsPlatformSupported ? MetalSupportProbe.MissingRequirement() : "macOS is required";
        if (missing is null) return true;
        MetalDormancy.ThrowIfRequired(missing);
        return false;
    }
}
