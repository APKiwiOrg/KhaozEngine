using System;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_pipeline_field;
using static KhaozEngine.Native.Interop.khaoz_gpu_pipeline_limit;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuFactory
{
    public IGpuPipeline CreateGraphicsPipeline(in GpuPipelineDescription d)
    {
        const string context = "a native Vulkan graphics pipeline";
        var shaders = CppGpuShaderSet.RequirePipelineShaders(d.ShaderSet, context);
        var declared = d.ResourceLayouts ?? [];
        var layouts = new CppGpuResourceLayout[declared.Length];
        var descriptions = new GpuResourceLayoutDescription[declared.Length];
        for (int i = 0; i < layouts.Length; i++)
        {
            layouts[i] = CppGpuResourceLayout.RequireLayout(declared[i], context);
            descriptions[i] = new(layouts[i].Elements.ToArray());
        }
        GpuShaderBindingCheck.RequireMatches(shaders.Program, descriptions);

        var handles = Array.ConvertAll(layouts, layout => layout.Handle);
        var spec = VulkanGraphicsPipelineSpec.For(d);
        var bindings = Array.ConvertAll(spec.VertexBindings, binding => new khaoz_gpu_vertex_binding
        {
            size = (uint)sizeof(khaoz_gpu_vertex_binding),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            stride = binding.Stride,
            per_instance = binding.PerInstance ? 1u : 0u,
        });
        var attributes = Array.ConvertAll(spec.VertexAttributes, attribute => new khaoz_gpu_vertex_attribute
        {
            size = (uint)sizeof(khaoz_gpu_vertex_attribute),
            version = KHAOZ_GPU_DESCRIPTOR_VERSION,
            binding = attribute.Binding,
            offset = attribute.Offset,
            format = (uint)attribute.Format,
        });

        var colors = spec.ColourFormats;
        var blends = spec.BlendAttachments;
        var attachments = new khaoz_gpu_pipeline_attachment[colors.Length];
        for (int i = 0; i < attachments.Length; i++)
            attachments[i] = DescribeAttachment(colors[i], blends[i]);

        uint sampleCount = spec.SampleCount;
        _ = VulkanFormats.ToSampleCount(sampleCount);

        var identity = VulkanPipelineIdentity.CandidateGraphics(shaders.DiagnosticIdentity, descriptions, spec);
        var construction = device.PipelineEvidence.Construction(identity, (Silk.NET.Vulkan.PipelineCreateFlags)
            device.DiagnosticConfiguration.PipelineCaptureFlags);
        var witnessJson = GpuPipelineDiagnosticJson.SerializeWitness(construction);

        fixed (ulong* layoutList = handles)
        fixed (khaoz_gpu_vertex_binding* bindingList = bindings)
        fixed (khaoz_gpu_vertex_attribute* attributeList = attributes)
        fixed (khaoz_gpu_pipeline_attachment* attachmentList = attachments)
        fixed (byte* witnessBytes = witnessJson)
        {
            var desc = new khaoz_gpu_graphics_pipeline_desc
            {
                size = (uint)sizeof(khaoz_gpu_graphics_pipeline_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                program = shaders.Handle,
                layouts = layoutList,
                layout_count = (uint)handles.Length,
                vertex_bindings = bindingList,
                vertex_binding_count = (uint)bindings.Length,
                vertex_attributes = attributeList,
                vertex_attribute_count = (uint)attributes.Length,
                colors = attachmentList,
                color_count = (uint)attachments.Length,
                has_depth = d.Outputs.Depth.HasValue ? 1u : 0u,
                depth_format = (uint)d.Outputs.Depth.GetValueOrDefault(),
                sample_count = sampleCount,
                topology = (uint)d.Topology,
                cull = (uint)d.Rasterizer.CullMode,
                fill = (uint)d.Rasterizer.FillMode,
                front_face = (uint)d.Rasterizer.FrontFace,
                depth_clip = d.Rasterizer.DepthClipEnabled ? 1u : 0u,
                depth_test = d.DepthStencil.DepthTestEnabled ? 1u : 0u,
                depth_write = d.DepthStencil.DepthWriteEnabled ? 1u : 0u,
                depth_compare = (uint)d.DepthStencil.Comparison,
            };
            desc.blend_constant[0] = d.BlendFactor.X;
            desc.blend_constant[1] = d.BlendFactor.Y;
            desc.blend_constant[2] = d.BlendFactor.Z;
            desc.blend_constant[3] = d.BlendFactor.W;

            ulong handle;
            khaoz_gpu_refusal refusal;
            var witness = new khaoz_gpu_pipeline_witness_desc
            {
                size = (uint)sizeof(khaoz_gpu_pipeline_witness_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                json = witnessBytes,
                json_bytes = (uint)witnessJson.Length,
            };
            int status = khaoz_gpu_graphics_pipeline_create_v2(device.Handle, &desc, &witness, &handle, &refusal);
            CheckPipelineDescriptor(in refusal, shaders.Program.Id);
            device.Check(status, in refusal, nameof(CreateGraphicsPipeline),
                refusal.subject == desc.program ? "shaders" : refusal.subject != 0 ? "layout" : nameof(d));
            return new CppGpuPipeline(device, handle, construction);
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

    static void CheckPipelineDescriptor(in khaoz_gpu_refusal refusal, string label)
    {
        CheckPipelineLimits(in refusal, nameof(CreateGraphicsPipeline));
        switch ((khaoz_gpu_reason)refusal.reason)
        {
            case KHAOZ_GPU_REASON_VERTEX_INPUT_MISSING:
            case KHAOZ_GPU_REASON_VERTEX_INPUT_TYPE:
                var reason = (khaoz_gpu_reason)refusal.reason == KHAOZ_GPU_REASON_VERTEX_INPUT_MISSING
                    ? ShaderValidationRefusal.VertexInputMissing : ShaderValidationRefusal.VertexInputTypeMismatch;
                throw new ShaderValidationException(reason, Message(nameof(CreateGraphicsPipeline)))
                { Label = label, Stage = GpuShaderStages.Vertex, Location = checked((int)refusal.binding) };
            case KHAOZ_GPU_REASON_VERTEX_SLOT:
                throw new ArgumentOutOfRangeException("slot", refusal.invalid_value, Message(nameof(CreateGraphicsPipeline)));
            case KHAOZ_GPU_REASON_VERTEX_ATTRIBUTE_ALIGNMENT:
                throw new ArgumentOutOfRangeException("offset", refusal.invalid_value, Message(nameof(CreateGraphicsPipeline)));
            case KHAOZ_GPU_REASON_VERTEX_STRIDE_ALIGNMENT:
                throw new ArgumentOutOfRangeException("stride", refusal.invalid_value, Message(nameof(CreateGraphicsPipeline)));
            case KHAOZ_GPU_REASON_PIPELINE_BINDINGS:
                throw new ShaderValidationException(ShaderValidationRefusal.BundleLayoutMismatch,
                    Message(nameof(CreateGraphicsPipeline)))
                { Label = label, Set = (int)refusal.invalid_value, Binding = (int)refusal.binding };
            case KHAOZ_GPU_REASON_PIPELINE_COLOR_BLEND:
                throw new VulkanFeatureException(VulkanFeatureRefusal.ColorAttachmentBlendUnsupported,
                    Message(nameof(CreateGraphicsPipeline)))
                {
                    FeatureName = "VK_FORMAT_FEATURE_COLOR_ATTACHMENT_BLEND_BIT",
                    Format = (GpuPixelFormat)refusal.invalid_value,
                    AttachmentIndex = (int)refusal.binding,
                };
            case KHAOZ_GPU_REASON_PIPELINE_ENUM:
                var field = (khaoz_gpu_pipeline_field)refusal.binding;
                string parameter = field switch
                {
                    KHAOZ_GPU_PIPELINE_FIELD_SAMPLE_COUNT => "sampleCount",
                    KHAOZ_GPU_PIPELINE_FIELD_VERTEX_FORMAT => "format",
                    _ => "value",
                };
                throw new ArgumentOutOfRangeException(parameter, PipelineEnum(field, refusal.invalid_value),
                    Message(nameof(CreateGraphicsPipeline)));
            case KHAOZ_GPU_REASON_PIPELINE_FEATURE:
                throw Unsupported((khaoz_gpu_pipeline_field)refusal.binding switch
                {
                    KHAOZ_GPU_PIPELINE_FIELD_DEPTH_CLAMP => VulkanFeatureChain.DepthClamp,
                    KHAOZ_GPU_PIPELINE_FIELD_INDEPENDENT_BLEND => VulkanFeatureChain.IndependentBlend,
                    KHAOZ_GPU_PIPELINE_FIELD_SAMPLE_COUNT => "Multisampling",
                    KHAOZ_GPU_PIPELINE_FIELD_PORTABILITY_STRIDE => "minVertexInputBindingStrideAlignment",
                    KHAOZ_GPU_PIPELINE_FIELD_PORTABILITY_ATTRIBUTE => "vertexAttributeAccessBeyondStride",
                    _ => VulkanFeatureChain.FillModeNonSolid,
                });
        }
    }

    static object PipelineEnum(khaoz_gpu_pipeline_field field, uint value) => field switch
    {
        KHAOZ_GPU_PIPELINE_FIELD_TOPOLOGY => (GpuPrimitiveTopology)value,
        KHAOZ_GPU_PIPELINE_FIELD_VERTEX_FORMAT => (GpuVertexElementFormat)value,
        KHAOZ_GPU_PIPELINE_FIELD_CULL => (GpuFaceCull)value,
        KHAOZ_GPU_PIPELINE_FIELD_FILL => (GpuPolygonFill)value,
        KHAOZ_GPU_PIPELINE_FIELD_FRONT_FACE => (GpuFrontFace)value,
        KHAOZ_GPU_PIPELINE_FIELD_COMPARE => (GpuComparison)value,
        KHAOZ_GPU_PIPELINE_FIELD_BLEND_FACTOR => (GpuBlendFactor)value,
        KHAOZ_GPU_PIPELINE_FIELD_BLEND_OPERATION => (GpuBlendFunction)value,
        KHAOZ_GPU_PIPELINE_FIELD_PIXEL_FORMAT => (GpuPixelFormat)value,
        _ => value,
    };

    static void CheckPipelineLimits(in khaoz_gpu_refusal refusal, string operation)
    {
        switch ((khaoz_gpu_reason)refusal.reason)
        {
            case KHAOZ_GPU_REASON_PIPELINE_DYNAMIC_LIMIT:
                VulkanDescriptorLimits.RequirePipelineWithinLimit((int)Math.Min(refusal.invalid_value, int.MaxValue),
                    (uint)refusal.limit, (int)refusal.binding);
                break;
            case KHAOZ_GPU_REASON_PIPELINE_DESCRIPTOR_LIMIT:
                throw new VulkanDescriptorLimitException(VulkanDescriptorLimitRefusal.PipelineDescriptorLimitExceeded,
                    Message(operation))
                {
                    LimitName = PipelineLimitName((khaoz_gpu_pipeline_limit)refusal.binding),
                    RequestedCount = (int)Math.Min(refusal.invalid_value, int.MaxValue),
                    Limit = (uint)refusal.limit,
                    Stage = refusal.shader_stage == 0 ? null : (GpuShaderStages)refusal.shader_stage,
                };
        }
    }

    static string PipelineLimitName(khaoz_gpu_pipeline_limit limit) => limit switch
    {
        KHAOZ_GPU_PIPELINE_LIMIT_BOUND_SETS => "maxBoundDescriptorSets",
        KHAOZ_GPU_PIPELINE_LIMIT_STAGE_SAMPLERS => "maxPerStageDescriptorSamplers",
        KHAOZ_GPU_PIPELINE_LIMIT_STAGE_UNIFORM_BUFFERS => "maxPerStageDescriptorUniformBuffers",
        KHAOZ_GPU_PIPELINE_LIMIT_STAGE_STORAGE_BUFFERS => "maxPerStageDescriptorStorageBuffers",
        KHAOZ_GPU_PIPELINE_LIMIT_STAGE_SAMPLED_IMAGES => "maxPerStageDescriptorSampledImages",
        KHAOZ_GPU_PIPELINE_LIMIT_STAGE_RESOURCES => "maxPerStageResources",
        KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_SAMPLERS => "maxDescriptorSetSamplers",
        KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_UNIFORM_BUFFERS => "maxDescriptorSetUniformBuffers",
        KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_STORAGE_BUFFERS => "maxDescriptorSetStorageBuffers",
        KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_SAMPLED_IMAGES => "maxDescriptorSetSampledImages",
        KHAOZ_GPU_PIPELINE_LIMIT_STAGE_STORAGE_IMAGES => "maxPerStageDescriptorStorageImages",
        KHAOZ_GPU_PIPELINE_LIMIT_LAYOUT_STORAGE_IMAGES => "maxDescriptorSetStorageImages",
        _ => throw new ArgumentOutOfRangeException(nameof(limit), limit, "Unknown native pipeline limit."),
    };
}

internal sealed partial class CppGpuPipeline(CppGpuDevice owner, ulong handle, GpuPipelineConstructionIdentity construction)
    : CppGpuDiagnosticPipeline(owner, handle, "graphics pipeline", construction), IGpuPipeline, IGpuBudgetedPipelineDiagnostics
{
    internal ulong HandleOrNone => HandleOrZero;

    internal ulong HandleForBinding
    {
        get
        {
            ulong handle = HandleOrZero;
            return handle != 0 ? handle : throw new GpuResourceOwnershipDisposedException(
                GpuResourceOwnershipRefusal.NativeHandleReleased, "VkPipeline", "The graphics pipeline is disposed.")
            {
                NativeHandleKind = "VkPipeline",
                ResourceKind = "graphics pipeline",
                Context = "binding graphics pipeline",
            };
        }
    }
}
