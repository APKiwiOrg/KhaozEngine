using System;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

/// <summary>Owns the GPU resources for one ocean FFT shape.</summary>
internal sealed class OceanFftResources : IDisposable
{
    readonly List<IDisposable> _owned = new();

    internal IGpuBuffer Uniforms { get; private set; } = null!;
    internal IGpuBuffer Spectrum { get; private set; } = null!;
    internal IGpuBuffer Foam { get; private set; } = null!;
    internal IGpuTexture StorageMap { get; private set; } = null!;
    internal IGpuTexture? MipMap { get; private set; }
    internal IGpuComputePipeline RowPipeline { get; private set; } = null!;
    internal IGpuComputePipeline ColumnPipeline { get; private set; } = null!;
    internal IGpuResourceSet[] RowSets { get; } = new IGpuResourceSet[2];
    internal IGpuResourceSet[] ColumnSets { get; } = new IGpuResourceSet[2];
    internal bool MayHaveSetupWork { get; private set; }

    internal void Initialize(IGpuResourceFactory factory, int resolution, int cascades, bool mipped)
    {
        string variant = OceanFftPrograms.Variant(resolution);
        GpuComputeProgram row = Render3DShaderBundle.GetCompute(OceanFftPrograms.Row, variant);
        GpuComputeProgram column = Render3DShaderBundle.GetCompute(OceanFftPrograms.Column, variant);
        var rowShader = Own(factory.CreateComputeShader(row));
        var columnShader = Own(factory.CreateComputeShader(column));
        rowShader.EnsureCompilationReady();
        columnShader.EnsureCompilationReady();
        rowShader.EnsureDeviceReady();
        columnShader.EnsureDeviceReady();
        MayHaveSetupWork = true;
        Build(factory, resolution, cascades, mipped, rowShader, columnShader);
    }

    void Build(IGpuResourceFactory factory, int resolution, int cascades, bool mipped,
        IGpuComputeShader rowShader, IGpuComputeShader columnShader)
    {
        uint texels = (uint)(resolution * resolution * cascades);
        Uniforms = Own(factory.CreateBuffer(new GpuBufferDescription(OceanFftProducer.UboBytes, GpuBufferUsage.UniformBuffer)));
        Spectrum = Own(factory.CreateBuffer(new GpuBufferDescription(
            texels * 16, GpuBufferUsage.StructuredBufferReadWrite, 16)));
        var work = new IGpuBuffer[2];
        for (int i = 0; i < work.Length; i++)
            work[i] = Own(factory.CreateBuffer(new GpuBufferDescription(
                texels * OceanFftPrograms.Fields * 8, GpuBufferUsage.StructuredBufferReadWrite, 8)));
        Foam = Own(factory.CreateBuffer(new GpuBufferDescription(
            texels * 4, GpuBufferUsage.StructuredBufferReadWrite, 4)));

        uint n = (uint)resolution;
        uint layers = (uint)(2 * cascades);
        StorageMap = Own(factory.CreateTexture(GpuTextureDescription.Texture2DArray(n, n,
            GpuPixelFormat.R16G16B16A16Float, GpuTextureUsage.Storage | GpuTextureUsage.Sampled, layers, 1)));
        // Vulkan storage image bindings cover one mip level, so the sampled chain has its own image.
        if (mipped)
            MipMap = Own(factory.CreateTexture(GpuTextureDescription.Texture2DArray(n, n,
                GpuPixelFormat.R16G16B16A16Float, GpuTextureUsage.Sampled | GpuTextureUsage.GenerateMipmaps,
                layers, (uint)WaterClipmap.MipCount(resolution))));

        var rowLayout = Own(factory.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("Params", GpuResourceKind.UniformBuffer, GpuShaderStages.Compute),
            new GpuResourceLayoutElement("H0Buf", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute),
            new GpuResourceLayoutElement("WorkBuf", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute))));
        var columnLayout = Own(factory.CreateResourceLayout(new GpuResourceLayoutDescription(
            new GpuResourceLayoutElement("Params", GpuResourceKind.UniformBuffer, GpuShaderStages.Compute),
            new GpuResourceLayoutElement("WorkBuf", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute),
            new GpuResourceLayoutElement("FoamBuf", GpuResourceKind.StructuredBufferReadWrite, GpuShaderStages.Compute),
            new GpuResourceLayoutElement("OceanMap", GpuResourceKind.TextureReadWrite, GpuShaderStages.Compute))));

        RowPipeline = Own(factory.CreateComputePipeline(new GpuComputePipelineDescription(rowShader, rowLayout)));
        ColumnPipeline = Own(factory.CreateComputePipeline(new GpuComputePipelineDescription(columnShader, columnLayout)));

        for (int i = 0; i < work.Length; i++)
        {
            RowSets[i] = Own(factory.CreateResourceSet(new GpuResourceSetDescription(rowLayout, Uniforms, Spectrum, work[i])));
            ColumnSets[i] = Own(factory.CreateResourceSet(new GpuResourceSetDescription(columnLayout, Uniforms, work[i], Foam, StorageMap)));
        }
    }

    T Own<T>(T resource) where T : IDisposable
    {
        _owned.Add(resource);
        return resource;
    }

    public void Dispose()
    {
        var release = new ResourceRelease();
        release.Retry(_owned);
        release.ThrowIfFailed();
    }
}
