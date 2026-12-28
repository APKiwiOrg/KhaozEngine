using System;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    internal IGpuBuffer? ManagedPointFaceUploadBuffer => ManagedOnly()._pointShadows?.FaceUniformBuffer;

    internal IGpuTexture? ManagedGradeAtlas => ManagedOnly()._post.GradeAtlas;

    internal ReadOnlySpan<IGpuBuffer> ManagedOutlineCompositeUploadBuffers => ManagedOnly()._targetOutlines.CompositeUploadBuffers;

    internal IGpuTexture? OutlineVisibleDepthForTests => ManagedOnly()._targetOutlines.VisibleDepthForTests;

    internal IGpuBuffer ManagedCascadeDepthUploadBuffer => ManagedOnly()._model.ShadowMap.CascadeUniformBuffer;

    internal (IGpuBuffer? Vertices, IGpuBuffer? Indices) ManagedClipmapUploadBuffers =>
        (ManagedOnly()._water.ClipmapVertexBuffer, _water.ClipmapIndexBuffer);

    internal IGpuTexture ManagedBathymetry => ManagedOnly()._water.BathymetryTexture;

    internal IGpuTexture ManagedOceanMap => ManagedOnly()._water.OceanMap;

    internal IGpuTexture ManagedWaterOptics(WaterOpticsHandle field) => ManagedOnly()._water.Optics.Resolve(field).Texture;

    internal ReadOnlySpan<byte> ManagedEffectVertices(khaoz_render_image_kind kind, bool additive) =>
        ManagedOnly().ReadManagedEffectVertices(kind, additive);

    ReadOnlySpan<byte> ReadManagedEffectVertices(khaoz_render_image_kind kind, bool additive) => kind switch
    {
        KHAOZ_RENDER_IMAGE_DISPLAY_BILLBOARDS => MemoryMarshal.AsBytes(
            CollectionsMarshal.AsSpan(additive ? _billboardAdditive : _billboardAlpha)),
        KHAOZ_RENDER_IMAGE_BEAMS when additive && _beamItems.Count > 0 => MemoryMarshal.AsBytes(
            CollectionsMarshal.AsSpan(_beamVerts)),
        KHAOZ_RENDER_IMAGE_TRAILS when _trailItems.Count > 0 => MemoryMarshal.AsBytes(
            CollectionsMarshal.AsSpan(additive ? _trailVertsAdditive : _trailVertsAlpha)),
        _ => default,
    };

    internal IGpuBuffer? ManagedFrameUploadBuffer(khaoz_render_image_kind kind) =>
        ManagedOnly().FindManagedFrameUploadBuffer(kind);

    IGpuBuffer? FindManagedFrameUploadBuffer(khaoz_render_image_kind kind) => kind switch
    {
        KHAOZ_RENDER_IMAGE_MODEL_FRAME => _model.SharedFrameUniforms,
        KHAOZ_RENDER_IMAGE_RIGID_INSTANCES => _model.RigidInstanceBuffer,
        KHAOZ_RENDER_IMAGE_TONE => _post.ToneBuffer,
        KHAOZ_RENDER_IMAGE_EDGE => _post.EdgeBuffer,
        KHAOZ_RENDER_IMAGE_FINAL => _post.FinalBuffer,
        KHAOZ_RENDER_IMAGE_STARFIELD => _starfield.UniformBuffer,
        KHAOZ_RENDER_IMAGE_DISPLAY_VIEW_PROJECTION => _lines.ViewProjectionBuffer,
        KHAOZ_RENDER_IMAGE_DISPLAY_LINES => _lines.VertexBuffer,
        KHAOZ_RENDER_IMAGE_POINT_LIGHTS => _model.PointLightBuffer,
        KHAOZ_RENDER_IMAGE_POINT_CLUSTERS => _model.PointLightClusterBuffer,
        KHAOZ_RENDER_IMAGE_BLOOM_BRIGHT => _post.BloomBrightBuffer,
        KHAOZ_RENDER_IMAGE_BLOOM_HORIZONTAL => _post.BloomHorizontalBuffer,
        KHAOZ_RENDER_IMAGE_BLOOM_VERTICAL => _post.BloomVerticalBuffer,
        KHAOZ_RENDER_IMAGE_BLOOM_COMPOSITE => _post.BloomCompositeBuffer,
        KHAOZ_RENDER_IMAGE_PALETTE => _post.PaletteBuffer,
        KHAOZ_RENDER_IMAGE_FXAA => _post.FxaaBuffer,
        KHAOZ_RENDER_IMAGE_DISTORTION_FRAME => _distortionRenderer.FrameBuffer,
        KHAOZ_RENDER_IMAGE_DISTORTION_INSTANCES => _distortionRenderer.InstanceBuffer,
        KHAOZ_RENDER_IMAGE_DISTORTION_APPLY => _post.DistortionApplyBuffer,
        KHAOZ_RENDER_IMAGE_TRANSITION_SOLID => _transitions.SolidBuffer,
        KHAOZ_RENDER_IMAGE_TRANSITION_CROSSFADE => _transitions.CrossfadeBuffer,
        KHAOZ_RENDER_IMAGE_DECAL_FRAME => _decalRenderer.FrameBuffer,
        KHAOZ_RENDER_IMAGE_AMBIENT_OCCLUSION => _res.AmbientOcclusion?.UniformBuffer,
        KHAOZ_RENDER_IMAGE_SKY => _sky.UniformBuffer,
        KHAOZ_RENDER_IMAGE_ATMOSPHERE => _atmosphere.Bindings.Uniforms,
        KHAOZ_RENDER_IMAGE_DEFORMED_VERTICES => _model.CpuSkinnedVertexBuffer,
        KHAOZ_RENDER_IMAGE_DEFORMED_INSTANCES => _model.CpuSkinnedInstanceBuffer,
        KHAOZ_RENDER_IMAGE_WATER_SLOTS => _water.SlotBuffer,
        KHAOZ_RENDER_IMAGE_WATER_QUADS => _water.QuadVertexBuffer,
        KHAOZ_RENDER_IMAGE_WATER_GRIDS => _water.GridVertexBuffer,
        KHAOZ_RENDER_IMAGE_WATER_SURFACE_TRANSFORMS => _water.BoundedTransformBuffer,
        KHAOZ_RENDER_IMAGE_WATER_VOLUMES => _model.WaterVolumeUploadBuffer,
        KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_SLOTS => _waterCaustics?.SlotUploadBuffer,
        KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_INSTANCES => _waterCaustics?.InstanceUploadBuffer,
        KHAOZ_RENDER_IMAGE_SILHOUETTES => _silhouettes.SlotUploadBuffer,
        KHAOZ_RENDER_IMAGE_OUTLINE_PARTS => _targetOutlines.PartUploadBuffer,
        KHAOZ_RENDER_IMAGE_FOLIAGE_SLOTS => _model.FoliageUniformBuffer,
        _ => null,
    };
}
