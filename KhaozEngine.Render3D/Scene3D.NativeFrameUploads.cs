using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    internal IGpuBuffer ManagedCascadeDepthUploadBuffer => _model.ShadowMap.CascadeUniformBuffer;

    internal IGpuBuffer? ManagedFrameUploadBuffer(khaoz_render_image_kind kind) => kind switch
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
        _ => null,
    };
}
