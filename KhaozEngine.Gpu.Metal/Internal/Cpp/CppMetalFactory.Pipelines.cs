using System;
using System.Text;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalResource;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalFactory
{
    internal const string GraphicsPipelineLabel = "A native Metal graphics pipeline";

    public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription d)
    {
        const string command = nameof(CreateGraphicsPipeline);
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
        shaders.Table.RequireLayoutShape(descriptions, GraphicsPipelineLabel);
        MetalVertexPlan.RequireNoCollision(d.VertexLayouts?.Count ?? 0, shaders.Table, GraphicsPipelineLabel);
        MetalVertexStream[] streams = MetalVertexPlan.Build(d.VertexLayouts, out var attributes);
        var state = new MetalGraphicsIdentityState(streams, attributes, MetalPipelineSpecs.ResolveState(d),
            MetalPipelineSpecs.ResolveColourAttachments(d, GraphicsPipelineLabel), MetalPipelineSpecs.ResolveDepthFormat(d.Outputs),
            MetalPipelineSpecs.ResolveStencilFormat(d.Outputs), d.Outputs.SampleCount);
        string identityLayout = MetalPipelineIdentity.LayoutDescriptions(descriptions);
        var diagnostics = new MetalPipelineDiagnostics(shaders.Evidence,
            MetalPipelineIdentity.Graphics(shaders.Evidence, identityLayout, state), identityLayout);
        byte[] witnessJson = SerializeWitness(diagnostics.ConstructionIdentity);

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
        fixed (byte* witnessBytes = witnessJson)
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
                sample_count = checked((uint)d.Outputs.SampleCount),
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
            var witness = new khaoz_gpu_pipeline_witness_desc
            {
                size = (uint)sizeof(khaoz_gpu_pipeline_witness_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                json = witnessBytes,
                json_bytes = (uint)witnessJson.Length,
            };
            int status = khaoz_gpu_graphics_pipeline_create_v2(owner, &desc, &witness, &result, &refusal);
            if (status != 0 && NativeGpuShaderRefusal.TranslateMetalPipeline(in refusal,
                    NativeGpuApi.Message(command), shaders.Program, nameof(d)) is { } apple)
                throw apple;
            CppMetalCall.Check(status, in refusal, command, nameof(d), "graphics pipeline");
            return new CppMetalPipeline(device, result, d.Rasterizer.ScissorTestEnabled, shaders, diagnostics);
        }
    }

    static byte[] SerializeWitness(GpuPipelineConstructionIdentity identity)
    {
        const int maxFlagsBytes = 16_384;
        const int maxDocumentBytes = 32_768;
        if (Encoding.UTF8.GetByteCount(identity.CompilerFlags) <= maxFlagsBytes)
        {
            byte[] document = GpuPipelineDiagnosticJson.SerializeWitness(identity);
            if (document.Length <= maxDocumentBytes) return document;
        }

        var flags = GpuDiagnosticIdentityEncoding.Text(identity.CompilerFlags, "metal.compiler-flags.utf8/1");
        return GpuPipelineDiagnosticJson.SerializeWitness(identity with { CompilerFlags = "metal.compiler-flags.sha256:" + flags.Sha256 });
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

internal sealed class CppMetalPipeline(CppMetalDevice owner, ulong handle, bool scissorEnabled, CppMetalShaderSet shaders,
    MetalPipelineDiagnostics diagnostics)
    : CppMetalDiagnosticPipeline(owner, handle, "graphics pipeline", shaders, diagnostics, compute: false), IGpuPipeline
{
    internal bool ScissorEnabled { get; } = scissorEnabled;
}
