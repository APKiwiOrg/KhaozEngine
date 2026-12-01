using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class FoliageShadowRenderer
{
    internal void DrawPrepared(IGpuCommandList cl, int cascade, IGpuBuffer vb, IGpuBuffer ib, int indexCount,
        GpuIndexFormat format, IGpuBuffer instances, uint start, uint count, IGpuResourceSet foliageSet,
        uint foliageSlot, IGpuResourceSet? cutout, IGpuResourceSet anchorSet, IGpuResourceLayout anchorLayout)
    {
        PreparePipelines(ordinary: false, anchorLayout);
        cl.SetPipeline(cutout is null ? _prepared!.Opaque : _prepared!.Cutout);
        _shadows.SetCascadeScissor(cl, cascade);
        cl.SetGraphicsResourceSet(0, _set, (uint)cascade * CascadeSlotBytes);
        cl.SetGraphicsResourceSet(1, foliageSet, foliageSlot * ModelRenderer.FoliageUniforms.SlotBytes);
        if (cutout is not null) cl.SetGraphicsResourceSet(2, cutout);
        cl.SetGraphicsResourceSet(3, anchorSet);
        cl.SetVertexBuffer(0, vb);
        cl.SetVertexBuffer(1, instances);
        cl.SetIndexBuffer(ib, format);
        cl.DrawIndexed((uint)indexCount, count, 0, 0, start);
    }
}
