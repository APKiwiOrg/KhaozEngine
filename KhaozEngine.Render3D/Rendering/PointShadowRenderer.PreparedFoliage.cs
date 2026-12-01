using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class PointShadowRenderer
{
    IGpuPipeline? _preparedFoliagePipeline;
    IGpuShaderSet? _preparedFoliageShaders;

    internal void DrawPreparedFoliage(IGpuCommandList cl, IGpuBuffer vb, IGpuBuffer ib, int indices,
        GpuIndexFormat format, IGpuBuffer instances, uint start, uint count, IGpuResourceSet anchor,
        FoliageShadowPreparation? preparation)
    {
        preparation?.Publish();
        cl.SetPipeline(_preparedFoliagePipeline!);
        cl.SetGraphicsResourceSet(1, anchor);
        cl.SetVertexBuffer(0, vb);
        cl.SetVertexBuffer(1, instances);
        cl.SetIndexBuffer(ib, format);
        cl.DrawIndexed((uint)indices, count, 0, 0, start);
    }

    internal FoliageShadowPreparation? PrepareFoliagePipeline(IGpuResourceLayout anchorLayout) =>
        _preparedFoliagePipeline is null ? CreateFoliagePreparation(anchorLayout) : null;

    FoliageShadowPreparation CreateFoliagePreparation(IGpuResourceLayout anchorLayout)
    {
        var construction = new ResourceConstruction(_gd.WaitForIdle, RollbackPreparedFoliageResource);
        try
        {
            var shaders = construction.Own(_gd.Factory.CreateShaders(Render3DShaderBundle.Get("foliage.prepared-point")));
            var pipeline = construction.Own(_gd.Factory.CreateGraphicsPipeline(new()
            {
                BlendAttachments = [GpuBlendAttachment.OverrideBlend],
                DepthStencil = GpuDepthStencilState.DepthOnlyLessEqual,
                Rasterizer = new(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise, true, true),
                Topology = GpuPrimitiveTopology.TriangleList,
                ResourceLayouts = [_layout, anchorLayout],
                ShaderSet = shaders,
                VertexLayouts = new(FoliageVertexLayouts.Create()),
                Outputs = new(GpuPixelFormat.D32FloatS8UInt, GpuPixelFormat.R32Float)
            }));
            return new(construction, () =>
            {
                _preparedFoliageShaders = shaders;
                _preparedFoliagePipeline = pipeline;
            });
        }
        catch
        {
            construction.Dispose();
            throw;
        }
    }

    void RollbackPreparedFoliageResource(IDisposable resource, bool canReleaseInline)
    {
        if (canReleaseInline) resource.Dispose();
        // The point owner's retired list is released from the tail.
        else _retired.Insert(0, resource);
    }

    void ReleasePreparedFoliage(ref ResourceRelease release) =>
        release.FreeEach(_preparedFoliagePipeline, _preparedFoliageShaders);
}
