using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class ModelRenderer
{
    IGpuResourceLayout? _preparedAnchorLayout;
    IGpuPipeline? _preparedFoliagePipeline, _preparedFoliageOpaquePipeline;
    IGpuShaderSet? _preparedFoliageShaders, _preparedFoliageOpaqueShaders;
    IGpuShaderSet? _preparedFoliageMotionShaders, _preparedFoliageOpaqueMotionShaders;
    internal IGpuResourceLayout PreparedAnchorLayout => _preparedAnchorLayout ??=
        _gd.Factory.CreateResourceLayout(new(new GpuResourceLayoutElement("SceneAnchor", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex)));

    internal IGpuResourceSet CreatePreparedFoliageAnchorSet(IGpuBuffer buffer) =>
        _gd.Factory.CreateResourceSet(new(PreparedAnchorLayout, buffer));

    internal void DrawPreparedFoliageMesh(IGpuCommandList cl, IGpuBuffer vb, IGpuBuffer ib, int indexCount,
        GpuIndexFormat format, IGpuBuffer instances, uint start, uint count, uint slot,
        IGpuResourceSet? material, IGpuResourceSet anchor, bool opaqueMaterial = false)
    {
        EnsurePreparedFoliagePipeline(opaqueMaterial);
        var receiver = opaqueMaterial ? OpaqueFoliageSet() : material ?? _defaultSet;
        cl.SetPipeline(opaqueMaterial ? _preparedFoliageOpaquePipeline! : _preparedFoliagePipeline!);
        cl.SetGraphicsResourceSet(0, receiver);
        cl.SetGraphicsResourceSet(1, _foliageSet!, slot * FoliageUniforms.SlotBytes);
        if (_motion is { } motion) cl.SetGraphicsResourceSet(2, motion.FrameSet);
        cl.SetGraphicsResourceSet(_motion is null ? 2u : 3u, anchor);
        cl.SetVertexBuffer(0, vb); cl.SetVertexBuffer(1, instances); cl.SetIndexBuffer(ib, format);
        cl.DrawIndexed((uint)indexCount, count, 0, 0, start);
    }
    internal void EnsurePreparedFoliagePipeline(bool opaqueMaterial = false) =>
        EnsurePreparedFoliagePipeline(opaqueMaterial, rollback: null);

    void EnsurePreparedFoliagePipeline(bool opaqueMaterial, ModelOutputRollback? rollback)
    {
        EnsureFoliagePipeline(rollback);
        if (opaqueMaterial)
        {
            const string ordinary = "foliage.prepared-opaque", motion = "foliage.prepared-opaque-motion";
            _preparedFoliageOpaquePipeline ??= PromoteFoliagePipeline(rollback, candidate =>
                BuildFoliageColourPipeline(FoliageOpaqueLayout(), ordinary, motion,
                    () => _preparedFoliageOpaqueShaders ??= _gd.Factory.CreateShaders(_modelPrograms.Get(ordinary)),
                    () => _preparedFoliageOpaqueMotionShaders ??= _gd.Factory.CreateShaders(_modelPrograms.Get(motion)),
                    candidate, prepared: true));
        }
        else
        {
            const string ordinary = "foliage.prepared-lit", motion = "foliage.prepared-lit-motion";
            _preparedFoliagePipeline ??= PromoteFoliagePipeline(rollback, candidate =>
                BuildFoliageColourPipeline(_layout, ordinary, motion,
                    () => _preparedFoliageShaders ??= _gd.Factory.CreateShaders(_modelPrograms.Get(ordinary)),
                    () => _preparedFoliageMotionShaders ??= _gd.Factory.CreateShaders(_modelPrograms.Get(motion)),
                    candidate, prepared: true));
        }
    }
}
