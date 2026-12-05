using System;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalResource;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalFactory
{
    public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription d)
    {
        const string command = nameof(CreateGraphicsPipeline);
        const string label = MetalGraphicsPipelinePlan.Label;
        ulong owner = device.RequireHandle();
        var shaders = RequireResource<CppMetalShaderSet>(d.ShaderSet, "shaders", "shader set", command);
        ulong program = shaders.RequireOwner(device, command, "shaders");
        var declared = d.ResourceLayouts ?? [];
        var handles = new ulong[declared.Length];
        var descriptions = new GpuResourceLayoutDescription[declared.Length];
        for (int i = 0; i < handles.Length; i++)
        {
            var layout = RequireResource<CppMetalLayout>(declared[i], "layout", "resource layout", command);
            handles[i] = layout.RequireOwner(device, command, "layout");
            descriptions[i] = layout.Description;
        }

        GpuShaderBindingCheck.RequireMatches(shaders.Program, descriptions);
        shaders.Table.RequireLayoutShape(descriptions, label);
        MetalVertexPlan.RequireNoCollision(d.VertexLayouts?.Count ?? 0, shaders.Table, label);
        MetalVertexStream[] streams = MetalVertexPlan.Build(d.VertexLayouts, out var attributes);
        _ = MetalPipelineSpecs.ResolveState(d);
        _ = MetalPipelineSpecs.ResolveColourAttachments(d, label);
        _ = MetalPipelineSpecs.ResolveDepthFormat(d.Outputs);
        _ = MetalPipelineSpecs.ResolveStencilFormat(d.Outputs);
        if (d.Outputs.SampleCount != 1)
            throw device.Unsupported(MetalCandidateOperationRefusal.TextureTransferNotImplemented, command);

        var bindings = Array.ConvertAll(streams, stream => new khaoz_gpu_vertex_binding
        {
            size = (uint)sizeof(khaoz_gpu_vertex_binding),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            stride = stream.Stride,
            per_instance = stream.StepFunction == ObjC.MTLVertexStepFunction.PerInstance ? stream.StepRate : 0,
        });
        var fields = Array.ConvertAll(attributes, field => new khaoz_gpu_vertex_attribute
        {
            size = (uint)sizeof(khaoz_gpu_vertex_attribute),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            binding = MetalVertexStreamIndex.ForSlot(field.BufferIndex),
            offset = field.OffsetBytes,
            format = (uint)field.Format,
        });
        var colors = d.Outputs.Colour ?? [];
        var attachments = new khaoz_gpu_pipeline_attachment[colors.Length];
        for (int i = 0; i < colors.Length; i++)
            attachments[i] = DescribeAttachment(colors[i], d.BlendAttachments[i]);
        fixed (ulong* layouts = handles)
        fixed (khaoz_gpu_vertex_binding* vertexBindings = bindings)
        fixed (khaoz_gpu_vertex_attribute* vertexAttributes = fields)
        fixed (khaoz_gpu_pipeline_attachment* colorAttachments = attachments)
        {
            var desc = new khaoz_gpu_graphics_pipeline_desc
            {
                size = (uint)sizeof(khaoz_gpu_graphics_pipeline_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                program = program,
                layouts = layouts,
                layout_count = (uint)handles.Length,
                vertex_bindings = vertexBindings,
                vertex_binding_count = (uint)bindings.Length,
                vertex_attributes = vertexAttributes,
                vertex_attribute_count = (uint)fields.Length,
                colors = colorAttachments,
                color_count = (uint)attachments.Length,
                has_depth = d.Outputs.Depth.HasValue ? 1u : 0u,
                depth_format = (uint)d.Outputs.Depth.GetValueOrDefault(),
                sample_count = 1,
                topology = (uint)d.Topology,
                cull = (uint)d.Rasterizer.CullMode,
                fill = (uint)d.Rasterizer.FillMode,
                front_face = (uint)d.Rasterizer.FrontFace,
                depth_clip = d.Rasterizer.DepthClipEnabled ? 1u : 0u,
                depth_test = d.DepthStencil.DepthTestEnabled ? 1u : 0u,
                depth_write = d.DepthStencil.DepthTestEnabled && d.DepthStencil.DepthWriteEnabled ? 1u : 0u,
                depth_compare = (uint)d.DepthStencil.Comparison,
            };
            desc.blend_constant[0] = d.BlendFactor.X;
            desc.blend_constant[1] = d.BlendFactor.Y;
            desc.blend_constant[2] = d.BlendFactor.Z;
            desc.blend_constant[3] = d.BlendFactor.W;

            khaoz_gpu_refusal refusal;
            ulong result;
            int status = khaoz_gpu_graphics_pipeline_create(owner, &desc, &result, &refusal);
            if (status != 0 && NativeGpuShaderRefusal.TranslateMetalPipeline(in refusal,
                    NativeGpuApi.Message(command), shaders.Program, nameof(d)) is { } apple)
                throw apple;
            CppMetalCall.Check(status, in refusal, command, nameof(d), "graphics pipeline");
            return new CppMetalPipeline(device, result, d.Rasterizer.ScissorTestEnabled);
        }
    }

    static khaoz_gpu_pipeline_attachment DescribeAttachment(GpuPixelFormat format, in GpuBlendAttachment blend)
        => new()
        {
            size = (uint)sizeof(khaoz_gpu_pipeline_attachment),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            format = (uint)format,
            blend_enabled = blend.BlendEnabled ? 1u : 0u,
            source_color = (uint)blend.SourceColorFactor,
            destination_color = (uint)blend.DestinationColorFactor,
            color_operation = (uint)blend.ColorFunction,
            source_alpha = (uint)blend.SourceAlphaFactor,
            destination_alpha = (uint)blend.DestinationAlphaFactor,
            alpha_operation = (uint)blend.AlphaFunction,
        };
}

internal sealed class CppMetalPipeline(CppMetalDevice owner, ulong handle, bool scissorEnabled)
    : CppMetalResource(owner, handle, "graphics pipeline"), IGpuPipeline
{
    internal bool ScissorEnabled { get; } = scissorEnabled;
}
