using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

/// <summary>
/// The model pass's temporal variants (TEMPORAL-FOUNDATIONS-DESIGN section 4). While the model framebuffer
/// carries the motion attachment, the pipelines this renderer builds also write screen-space motion, and what they read
/// lives in <see cref="ModelMotionResources"/>. With temporal rendering off <see cref="_motion"/> stays null, so no
/// variant, buffer or layout exists.
/// </summary>
internal sealed partial class ModelRenderer
{
    ModelMotionResources? _motion;

    /// <summary>The temporal resources, null while the model framebuffer has no motion attachment.</summary>
    internal ModelMotionResources? Motion => _motion;

    // The temporal members exist only while the model target carries the motion attachment. A call without it is a
    // wiring error in the frame, so it says so instead of failing on a null.
    ModelMotionResources RequireMotion() => _motion ?? throw new InvalidOperationException(
        "The model renderer has no motion resources: it was built against a target without the motion attachment, so "
        + "temporal rendering is off for this frame.");

    /// <summary>The state every opaque model-pass variant shares with its base pipeline. Only the program, the layouts
    /// and the vertex streams differ between paths.</summary>
    static IGpuPipeline OpaqueMotionPipeline(IGpuResourceFactory factory, GpuOutputDescription outputs,
        IGpuShaderSet shaders, IGpuResourceLayout[] layouts, List<GpuVertexLayoutDescription> vertexLayouts) =>
        factory.CreateGraphicsPipeline(new GpuPipelineDescription
        {
            BlendFactor = Vector4.Zero,
            BlendAttachments = ModelTargetBlends.Opaque(outputs),
            DepthStencil = GpuDepthStencilState.DepthOnlyLessEqual,
            Rasterizer = new GpuRasterizerState(GpuFaceCull.None, GpuPolygonFill.Solid, GpuFrontFace.Clockwise,
                depthClipEnabled: true, scissorTestEnabled: false),
            Topology = GpuPrimitiveTopology.TriangleList,
            ResourceLayouts = layouts,
            ShaderSet = shaders,
            VertexLayouts = vertexLayouts,
            Outputs = outputs,
        });

    static IGpuPipeline ReadyModelPipeline(IGpuResourceFactory factory, GpuOutputDescription outputs,
        IGpuShaderSet shaders, IGpuResourceLayout[] layouts, List<GpuVertexLayoutDescription> vertexLayouts,
        ModelOutputRollback rollback)
    {
        using var construction = new ResourceConstruction(releaseOnRollback: rollback.ReleasePipeline);
        var pipeline = construction.Own(OpaqueMotionPipeline(factory, outputs, shaders, layouts, vertexLayouts));
        construction.Commit();
        return pipeline;
    }

    IGpuPipeline CreateRigidMotionPipeline(IGpuResourceFactory factory, GpuOutputDescription outputs,
        GpuVertexLayoutDescription vertexLayout, GpuVertexLayoutDescription instanceLayout,
        CompiledModelOutputShaders shaders, ModelOutputRollback rollback)
    {
        ModelMotionResources motion = RequireMotion();
        return shaders.Select(outputs, "model.rigid", "model.rigid-motion", () => _shaders, () => motion.RigidShaders,
            set => ReadyModelPipeline(factory, outputs, set, [_layout, motion.RigidLayout],
                [vertexLayout, instanceLayout, ModelMotionResources.SlotLayout], rollback), rollback.ReleaseDependency);
    }

    IGpuPipeline CreateSkinnedPipeline(IGpuResourceFactory factory, GpuOutputDescription outputs,
        GpuVertexLayoutDescription vertexLayout, CompiledModelOutputShaders shaders, ModelOutputRollback rollback,
        bool dissolve)
    {
        ModelMotionResources? motion = _motion;
        IGpuResourceLayout[] layouts = motion is null
            ? [_skinnedMainLayout, _skinnedFragLayout, _bonePalette.Layout]
            : [_skinnedMainLayout, _skinnedFragLayout, _bonePalette.Layout, motion.SkinnedPalette.Layout];
        return shaders.Select(outputs, dissolve ? "model.skinned-dissolve" : "model.skinned",
            dissolve ? "model.skinned-dissolve-motion" : "model.skinned-motion",
            () => dissolve ? _skinnedDissolveShaders : _skinnedShaders,
            () => dissolve ? motion!.SkinnedDissolveShaders : motion!.SkinnedShaders,
            set => ReadyModelPipeline(factory, outputs, set, layouts, [vertexLayout], rollback),
            rollback.ReleaseDependency);
    }

    IGpuPipeline? _cpuSkinnedMotionPipeline;

    IGpuPipeline CreateCpuSkinnedMotionPipeline(IGpuResourceFactory factory, GpuOutputDescription outputs,
        GpuVertexLayoutDescription vertexLayout, GpuVertexLayoutDescription instanceLayout,
        CompiledModelOutputShaders shaders, ModelOutputRollback rollback, bool dissolve)
    {
        ModelMotionResources motion = RequireMotion();
        return shaders.Select(outputs, dissolve ? "model.rigid-dissolve" : "model.rigid",
            dissolve ? "model.cpu-skinned-dissolve-motion" : "model.cpu-skinned-motion",
            () => dissolve ? _dissolveShaders : _shaders,
            () => dissolve ? motion.CpuSkinnedDissolveShaders : motion.CpuSkinnedShaders,
            set => ReadyModelPipeline(factory, outputs, set, [_layout, motion.FrameLayout],
                [vertexLayout, instanceLayout, ModelMotionResources.CpuPreviousLayout], rollback),
            rollback.ReleaseDependency);
    }

    /// <summary>Bind the pipeline non-dissolving CPU-skinned draws use: the rigid pipeline, as CPU skinning always has,
    /// or the CPU-skinned variant while the target is temporal. Dissolving draws keep <see cref="BindDissolvePass"/>,
    /// whose pipeline is the CPU-skinned dissolve variant while temporal.</summary>
    public void BindCpuSkinnedPass(IGpuCommandList cl) => cl.SetPipeline(_cpuSkinnedMotionPipeline ?? _pipeline);

    /// <summary>Upload last frame's CPU-skinned positions, before the model pass. Returns the bytes uploaded.</summary>
    internal long UploadCpuSkinnedPrevious(IGpuCommandList cl, ReadOnlySpan<Vector3> positions)
        => RequireMotion().UploadCpuPrevious(cl, positions);

    /// <summary>Hold a last-frame slot per GPU-skinned caster.</summary>
    internal void EnsureSkinnedMotionCapacity(uint slotCount) => RequireMotion().SkinnedPalette.EnsureCapacity(slotCount);

    /// <summary>Pack one caster's last frame into its slot.</summary>
    internal void PackSkinnedMotion(uint slot, in Matrix4x4 previousWorld, ReadOnlySpan<Matrix4x4> previousBones)
        => RequireMotion().SkinnedPalette.Pack(slot, previousWorld, previousBones);

    /// <summary>Upload every packed last-frame slot, before any skinned draw. Returns the bytes uploaded.</summary>
    internal long UploadSkinnedMotion(IGpuCommandList cl) => RequireMotion().SkinnedPalette.Upload(cl);

    /// <summary>Upload this frame's motion block. Once per temporal frame, before the model pass. Returns the bytes
    /// uploaded.</summary>
    internal long UploadMotionFrame(IGpuCommandList cl, in MotionFrameUbo frame) => RequireMotion().UploadFrame(cl, frame);

    /// <summary>Upload one motion slot per grouped instance and the previous transforms they index, before the model
    /// pass. Returns the bytes uploaded.</summary>
    internal long UploadRigidMotion(IGpuCommandList cl, ReadOnlySpan<float> slots, ReadOnlySpan<Matrix4x4> previous)
        => RequireMotion().UploadRigid(cl, slots, previous);

}
