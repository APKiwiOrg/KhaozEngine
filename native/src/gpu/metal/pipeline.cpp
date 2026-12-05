#include "pipeline.hpp"
#include "api.hpp"
#include "driver_refusal.hpp"
#include "legacy.hpp"
#include "pipeline_reflection.hpp"

#include <algorithm>

namespace khaoz::metal {
using namespace gpu;
namespace {

[[noreturn]] void refuse_enum(khaoz_gpu_pipeline_field field, uint32_t value) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_ENUM);
    details.binding = abi_u32(field);
    details.invalid_value = value;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "Invalid Metal pipeline state"};
}

template <class T, std::size_t N>
T select(uint32_t raw, khaoz_gpu_pipeline_field field, const std::array<T, N>& table) {
    if (raw >= table.size())
        refuse_enum(field, raw);
    return table[raw];
}

constexpr std::array topologies{MTL::PrimitiveTypeTriangle, MTL::PrimitiveTypeTriangleStrip, MTL::PrimitiveTypeLine,
                                MTL::PrimitiveTypeLineStrip, MTL::PrimitiveTypePoint};
constexpr std::array topology_classes{MTL::PrimitiveTopologyClassTriangle, MTL::PrimitiveTopologyClassTriangle,
                                      MTL::PrimitiveTopologyClassLine, MTL::PrimitiveTopologyClassLine,
                                      MTL::PrimitiveTopologyClassPoint};
constexpr std::array culls{MTL::CullModeBack, MTL::CullModeFront, MTL::CullModeNone};
constexpr std::array fills{MTL::TriangleFillModeFill, MTL::TriangleFillModeLines};
constexpr std::array windings{MTL::WindingClockwise, MTL::WindingCounterClockwise};
constexpr std::array vertex_formats{MTL::VertexFormatFloat, MTL::VertexFormatFloat2, MTL::VertexFormatFloat3,
                                    MTL::VertexFormatFloat4};
constexpr std::array blends{MTL::BlendFactorZero,
                            MTL::BlendFactorOne,
                            MTL::BlendFactorSourceColor,
                            MTL::BlendFactorOneMinusSourceColor,
                            MTL::BlendFactorSourceAlpha,
                            MTL::BlendFactorOneMinusSourceAlpha,
                            MTL::BlendFactorDestinationColor,
                            MTL::BlendFactorOneMinusDestinationColor,
                            MTL::BlendFactorDestinationAlpha,
                            MTL::BlendFactorOneMinusDestinationAlpha,
                            MTL::BlendFactorBlendColor,
                            MTL::BlendFactorOneMinusBlendColor};
constexpr std::array blend_ops{MTL::BlendOperationAdd, MTL::BlendOperationSubtract, MTL::BlendOperationReverseSubtract,
                               MTL::BlendOperationMin, MTL::BlendOperationMax};
constexpr std::array compare{MTL::CompareFunctionNever,        MTL::CompareFunctionLess,
                             MTL::CompareFunctionEqual,        MTL::CompareFunctionLessEqual,
                             MTL::CompareFunctionGreater,      MTL::CompareFunctionNotEqual,
                             MTL::CompareFunctionGreaterEqual, MTL::CompareFunctionAlways};

image_format checked_format(uint32_t raw, bool depth) {
    const auto mapped = pixel_format(raw, depth);
    if (mapped.metal == MTL::PixelFormatInvalid || mapped.depth != depth)
        refuse_enum(KHAOZ_GPU_PIPELINE_FIELD_PIXEL_FORMAT, raw);
    return mapped;
}

void configure_color(MTL::RenderPipelineColorAttachmentDescriptor& output, const khaoz_gpu_pipeline_attachment& input) {
    output.setPixelFormat(checked_format(input.format, false).metal);
    output.setBlendingEnabled(input.blend_enabled != 0);
    output.setSourceRGBBlendFactor(select(input.source_color, KHAOZ_GPU_PIPELINE_FIELD_BLEND_FACTOR, blends));
    output.setDestinationRGBBlendFactor(select(input.destination_color, KHAOZ_GPU_PIPELINE_FIELD_BLEND_FACTOR, blends));
    output.setSourceAlphaBlendFactor(select(input.source_alpha, KHAOZ_GPU_PIPELINE_FIELD_BLEND_FACTOR, blends));
    output.setDestinationAlphaBlendFactor(
        select(input.destination_alpha, KHAOZ_GPU_PIPELINE_FIELD_BLEND_FACTOR, blends));
    output.setRgbBlendOperation(select(input.color_operation, KHAOZ_GPU_PIPELINE_FIELD_BLEND_OPERATION, blend_ops));
    output.setAlphaBlendOperation(select(input.alpha_operation, KHAOZ_GPU_PIPELINE_FIELD_BLEND_OPERATION, blend_ops));
}

NS::SharedPtr<MTL::VertexDescriptor> configure_vertices(std::vector<vertex_stream>& streams,
                                                        const khaoz_gpu_graphics_pipeline_desc& desc) {
    const auto vertex = NS::TransferPtr(MTL::VertexDescriptor::alloc()->init());
    for (uint32_t slot = 0; slot < desc.vertex_binding_count; ++slot) {
        const auto& stream = descriptor(&desc.vertex_bindings[slot]);
        if (stream.stride == 0 || stream.stride % 4 != 0)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_VERTEX_STRIDE_ALIGNMENT,
                   "Invalid Metal vertex stride");
        auto* layout = vertex->layouts()->object(buffer_argument_limit - 1 - slot);
        layout->setStride(stream.stride);
        layout->setStepFunction(stream.per_instance == 0 ? MTL::VertexStepFunctionPerVertex
                                                         : MTL::VertexStepFunctionPerInstance);
        layout->setStepRate(std::max(1u, stream.per_instance));
        streams.push_back({stream.stride, 0, stream.per_instance});
    }
    for (uint32_t location = 0; location < desc.vertex_attribute_count; ++location) {
        const auto& field = descriptor(&desc.vertex_attributes[location]);
        const auto type = select(field.format, KHAOZ_GPU_PIPELINE_FIELD_VERTEX_FORMAT, vertex_formats);
        if (field.binding >= streams.size())
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_VERTEX_SLOT,
                   "The Metal vertex attribute has no stream");
        const auto bytes = 4 * (field.format + 1);
        auto& stream = streams[field.binding];
        if (field.offset % 4 != 0 || field.offset > stream.stride || bytes > stream.stride - field.offset)
            refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_VERTEX_ATTRIBUTE_ALIGNMENT,
                   "Invalid Metal vertex attribute window");
        stream.attribute_end = std::max(stream.attribute_end, field.offset + bytes);
        auto* attribute = vertex->attributes()->object(location);
        attribute->setFormat(type);
        attribute->setBufferIndex(buffer_argument_limit - 1 - field.binding);
        attribute->setOffset(field.offset);
    }
    return vertex;
}

} // namespace

graphics_pipeline::graphics_pipeline(MTL::Device& adapter, khaoz_gpu_handle owner,
                                     const khaoz_gpu_graphics_pipeline_desc& desc)
    : samples(desc.sample_count) {
    if (!valid_sample_count(adapter, samples))
        refuse_enum(KHAOZ_GPU_PIPELINE_FIELD_SAMPLE_COUNT, desc.sample_count);
    if (desc.color_count > color_attachment_limit || desc.layout_count > set_limit ||
        desc.vertex_binding_count > buffer_argument_limit || desc.vertex_attribute_count > 31)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
               "The Metal pipeline exceeds its table sizes");
    require_data(desc.layouts, desc.layout_count);
    require_data(desc.colors, desc.color_count);
    require_data(desc.vertex_bindings, desc.vertex_binding_count);
    require_data(desc.vertex_attributes, desc.vertex_attribute_count);
    const auto program = registry().get<shader_program>(owner, desc.program, KHAOZ_GPU_KIND_SHADER_PROGRAM);
    for (uint32_t slot = 0; slot < desc.layout_count; ++slot)
        layouts.push_back(layout_for(owner, desc.layouts[slot]));
    require_graphics_layout_shape(program->bindings, layouts);
    topology = select(desc.topology, KHAOZ_GPU_PIPELINE_FIELD_TOPOLOGY, topologies);
    cull = select(desc.cull, KHAOZ_GPU_PIPELINE_FIELD_CULL, culls);
    fill = select(desc.fill, KHAOZ_GPU_PIPELINE_FIELD_FILL, fills);
    winding = select(desc.front_face, KHAOZ_GPU_PIPELINE_FIELD_FRONT_FACE, windings);
    clip = desc.depth_clip != 0 ? MTL::DepthClipModeClip : MTL::DepthClipModeClamp;
    std::ranges::copy(desc.blend_constant, blend.begin());

    const auto settings = NS::TransferPtr(MTL::RenderPipelineDescriptor::alloc()->init());
    settings->setRasterSampleCount(samples);
    settings->setVertexFunction(program->stages[0]->function.get());
    settings->setFragmentFunction(program->stages[1]->function.get());
    settings->setInputPrimitiveTopology(topology_classes[desc.topology]);
    const auto vertex = configure_vertices(streams, desc);
    if (!streams.empty())
        settings->setVertexDescriptor(vertex.get());
    for (uint32_t index = 0; index < desc.color_count; ++index) {
        const auto& attachment = descriptor(&desc.colors[index]);
        configure_color(*settings->colorAttachments()->object(index), attachment);
        colors.push_back(attachment.format);
    }
    if (desc.has_depth != 0) {
        const auto format = checked_format(desc.depth_format, true);
        settings->setDepthAttachmentPixelFormat(format.metal);
        if (format.stencil)
            settings->setStencilAttachmentPixelFormat(format.metal);
        depth_format = desc.depth_format;
        const auto state = NS::TransferPtr(MTL::DepthStencilDescriptor::alloc()->init());
        state->setDepthCompareFunction(desc.depth_test != 0
                                           ? select(desc.depth_compare, KHAOZ_GPU_PIPELINE_FIELD_COMPARE, compare)
                                           : MTL::CompareFunctionAlways);
        state->setDepthWriteEnabled(desc.depth_test != 0 && desc.depth_write != 0);
        depth = NS::TransferPtr(adapter.newDepthStencilState(state.get()));
        if (!depth)
            refuse_apple(KHAOZ_GPU_REASON_METAL_RENDER_PIPELINE_REJECTED, nullptr, "newDepthStencilState");
    }

    NS::Error* error{};
    MTL::AutoreleasedRenderPipelineReflection reflection{};
    render = NS::TransferPtr(
        adapter.newRenderPipelineState(settings.get(), MTL::PipelineOptionBindingInfo, &reflection, &error));
    if (!render || reflection == nullptr)
        refuse_apple(KHAOZ_GPU_REASON_METAL_RENDER_PIPELINE_REJECTED, error, "newRenderPipelineState");
    const auto bindings = reflected_graphics_bindings(*reflection, program->bindings);
    arguments = plan_arguments(bindings, layouts, desc.vertex_binding_count);
}

} // namespace khaoz::metal

using namespace khaoz::gpu;
using namespace khaoz::metal;

khaoz_status khaoz::metal::legacy::graphics_pipeline_create(khaoz_gpu_handle owner,
                                                            const khaoz_gpu_graphics_pipeline_desc* input,
                                                            khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    clear_if_present(id);
    return with_device(owner, refusal, [&](auto& device) {
        auto& result = output(id);
        auto pipeline = std::make_shared<graphics_pipeline>(device.adapter(), owner, descriptor(input));
        result = registry().add(owner, KHAOZ_GPU_KIND_GRAPHICS_PIPELINE, pipeline);
    });
}

khaoz_status khaoz::metal::legacy::graphics_pipeline_create_v2(khaoz_gpu_handle owner,
                                                               const khaoz_gpu_graphics_pipeline_desc* input,
                                                               const khaoz_gpu_pipeline_witness_desc* witness,
                                                               khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    if (witness == nullptr)
        return graphics_pipeline_create(owner, input, id, refusal);
    clear_if_present(id);
    return with_device(owner, refusal, [&](auto&) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_DIAGNOSTICS_UNAVAILABLE);
        details.subject = owner;
        details.binding = abi_u32(KHAOZ_GPU_DIAGNOSTIC_BACKEND_UNAVAILABLE);
        details.invalid_value = abi_u32(KHAOZ_GPU_DIAGNOSTIC_PIPELINE_METADATA);
        throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details,
                            "The Metal candidate does not collect pipeline construction witnesses"};
    });
}
