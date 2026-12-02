using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class ModelRenderer
{
    IGpuResourceLayout? _foliageOpaqueLayout;
    IGpuResourceSet? _foliageOpaqueSet, _foliageOpaqueDefault;
    IGpuPipeline? _foliageOpaquePipeline;
    IGpuShaderSet? _foliageOpaqueShaders, _foliageOpaqueMotionShaders;

    IGpuResourceLayout FoliageOpaqueLayout() => _foliageOpaqueLayout ??=
        _gd.Factory.CreateResourceLayout(new GpuResourceLayoutDescription(
            AppendWaterVolumeLayout(AtmosphereBindings.AppendLayout(
                new("U", GpuResourceKind.UniformBuffer, GpuShaderStages.Vertex | GpuShaderStages.Fragment),
                new("PointLights", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Fragment),
                new("PointLightClusters", GpuResourceKind.StructuredBufferReadOnly, GpuShaderStages.Fragment),
                new("ShadowMap", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
                new("ShadowSamp", GpuResourceKind.Sampler, GpuShaderStages.Fragment),
                new("PointShadowMap", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment),
                new("PointShadowTransientMap", GpuResourceKind.TextureReadOnly, GpuShaderStages.Fragment)))));

    IGpuPipeline OpaqueFoliagePipeline(ModelOutputRollback? rollback = null) =>
        _foliageOpaquePipeline ??= PromoteFoliagePipeline(rollback, candidate =>
            BuildFoliageColourPipeline(FoliageOpaqueLayout(), "foliage.opaque", "foliage.opaque-motion",
                () => _foliageOpaqueShaders ??= _gd.Factory.CreateShaders(_modelPrograms.Get("foliage.opaque")),
                () => _foliageOpaqueMotionShaders ??= _gd.Factory.CreateShaders(_modelPrograms.Get("foliage.opaque-motion")),
                candidate));

    IGpuResourceSet OpaqueFoliageSet()
    {
        // Light buffers and shadow atlases can replace the ordinary default before the next foliage draw.
        if (!ReferenceEquals(_foliageOpaqueDefault, _defaultSet))
        {
            var old = _foliageOpaqueSet;
            _foliageOpaqueSet = _gd.Factory.CreateResourceSet(new GpuResourceSetDescription(_foliageOpaqueLayout!,
                AppendWaterVolumeResources(_atmosphere.AppendResources(_ubo, _pointLightBuffer,
                    _pointLightClusterBuffer, _shadowMap.ShadowTexture, _shadowMap.ShadowSampler,
                    _pointShadowTexture, _pointShadowTransientTexture))));
            _foliageOpaqueDefault = _defaultSet;
            _retired.Retire(old);
        }
        return _foliageOpaqueSet!;
    }
}
