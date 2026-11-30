#include "dispatch.hpp"
#include "pixel_format.hpp"

#include <algorithm>
#include <array>
#include <utility>

namespace khaoz::vulkan {
namespace {

using namespace khaoz::gpu;

[[noreturn]] void unmapped(khaoz_gpu_pipeline_field field, uint32_t value) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_ENUM);
    details.binding = abi_u32(field);
    details.invalid_value = value;
    throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The pipeline enum value is invalid"};
}

template <class T, size_t N> T select(uint32_t index, khaoz_gpu_pipeline_field field, const std::array<T, N>& values) {
    if (index >= values.size())
        unmapped(field, index);
    return values[index];
}

void require_state(bool supported, khaoz_gpu_pipeline_field field) {
    if (supported)
        return;
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_FEATURE);
    details.binding = abi_u32(field);
    throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "The adapter does not support the requested pipeline state"};
}

void require_limits(bool valid) {
    if (!valid)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT,
               "The graphics pipeline exceeds the adapter limits");
}

struct vertex_input {
    std::vector<VkVertexInputBindingDescription> bindings;
    std::vector<VkVertexInputAttributeDescription> attributes;

    vertex_input(const VkPhysicalDeviceLimits& limits, const khaoz_gpu_graphics_pipeline_desc& desc) {
        require_data(desc.vertex_bindings, desc.vertex_binding_count);
        require_data(desc.vertex_attributes, desc.vertex_attribute_count);
        require_limits(desc.vertex_binding_count <= limits.maxVertexInputBindings &&
                       desc.vertex_attribute_count <= limits.maxVertexInputAttributes);
        for (const auto& item : std::span(desc.vertex_bindings, desc.vertex_binding_count)) {
            const auto& binding = descriptor(&item);
            require_limits(binding.stride <= limits.maxVertexInputBindingStride && binding.per_instance <= 1);
            bindings.push_back(
                {static_cast<uint32_t>(bindings.size()), binding.stride,
                 binding.per_instance != 0 ? VK_VERTEX_INPUT_RATE_INSTANCE : VK_VERTEX_INPUT_RATE_VERTEX});
        }
        for (const auto& item : std::span(desc.vertex_attributes, desc.vertex_attribute_count)) {
            const auto& attribute = descriptor(&item);
            require_limits(attribute.binding < bindings.size() &&
                           attribute.offset <= limits.maxVertexInputAttributeOffset);
            const auto format = select(attribute.format, KHAOZ_GPU_PIPELINE_FIELD_VERTEX_FORMAT,
                                       std::array{VK_FORMAT_R32_SFLOAT, VK_FORMAT_R32G32_SFLOAT,
                                                  VK_FORMAT_R32G32B32_SFLOAT, VK_FORMAT_R32G32B32A32_SFLOAT});
            attributes.push_back(
                {static_cast<uint32_t>(attributes.size()), attribute.binding, format, attribute.offset});
        }
    }
};

VkBlendFactor blend_factor(uint32_t value) {
    return select(value, KHAOZ_GPU_PIPELINE_FIELD_BLEND_FACTOR,
                  std::array{VK_BLEND_FACTOR_ZERO, VK_BLEND_FACTOR_ONE, VK_BLEND_FACTOR_SRC_COLOR,
                             VK_BLEND_FACTOR_ONE_MINUS_SRC_COLOR, VK_BLEND_FACTOR_SRC_ALPHA,
                             VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA, VK_BLEND_FACTOR_DST_COLOR,
                             VK_BLEND_FACTOR_ONE_MINUS_DST_COLOR, VK_BLEND_FACTOR_DST_ALPHA,
                             VK_BLEND_FACTOR_ONE_MINUS_DST_ALPHA, VK_BLEND_FACTOR_CONSTANT_COLOR,
                             VK_BLEND_FACTOR_ONE_MINUS_CONSTANT_COLOR});
}

VkBlendOp blend_operation(uint32_t value) {
    return select(value, KHAOZ_GPU_PIPELINE_FIELD_BLEND_OPERATION,
                  std::array{VK_BLEND_OP_ADD, VK_BLEND_OP_SUBTRACT, VK_BLEND_OP_REVERSE_SUBTRACT, VK_BLEND_OP_MIN,
                             VK_BLEND_OP_MAX});
}

VkFormat pipeline_depth_format(uint32_t value) {
    const auto format = find_depth_format(value);
    if (format == VK_FORMAT_UNDEFINED)
        unmapped(KHAOZ_GPU_PIPELINE_FIELD_PIXEL_FORMAT, value);
    return format;
}

VkSampleCountFlagBits samples(uint32_t count) {
    switch (count) {
    case 0:
    case 1:
        return VK_SAMPLE_COUNT_1_BIT;
    case 2:
    case 4:
    case 8:
    case 16:
    case 32: {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_FEATURE);
        details.binding = abi_u32(KHAOZ_GPU_PIPELINE_FIELD_SAMPLE_COUNT);
        details.invalid_value = count;
        throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "The graphics pipeline requires multisampling"};
    }
    default:
        unmapped(KHAOZ_GPU_PIPELINE_FIELD_SAMPLE_COUNT, count);
    }
}

struct outputs {
    std::vector<VkFormat> colors;
    std::vector<VkPipelineColorBlendAttachmentState> blends;
    VkFormat depth{VK_FORMAT_UNDEFINED};
    VkFormat stencil{VK_FORMAT_UNDEFINED};
    VkSampleCountFlagBits sample_count;

    outputs(const device& owner, const khaoz_gpu_graphics_pipeline_desc& desc)
        : sample_count(samples(desc.sample_count)) {
        require_data(desc.colors, desc.color_count);
        require_limits(desc.color_count <= owner.physical.properties.limits.maxColorAttachments && desc.has_depth <= 1);
        if (desc.has_depth != 0) {
            depth = pipeline_depth_format(desc.depth_format);
            if (depth != VK_FORMAT_D32_SFLOAT)
                stencil = depth;
            require_support(owner, depth, KHAOZ_GPU_TEXTURE_DEPTH_STENCIL);
        }

        constexpr VkColorComponentFlags all_channels =
            abi_u32(VK_COLOR_COMPONENT_R_BIT) | abi_u32(VK_COLOR_COMPONENT_G_BIT) | abi_u32(VK_COLOR_COMPONENT_B_BIT) |
            abi_u32(VK_COLOR_COMPONENT_A_BIT);
        for (const auto& item : std::span(desc.colors, desc.color_count)) {
            const auto& attachment = descriptor(&item);
            const auto format = find_color_format(attachment.format).format;
            if (format == VK_FORMAT_UNDEFINED)
                unmapped(KHAOZ_GPU_PIPELINE_FIELD_PIXEL_FORMAT, attachment.format);
            require_support(owner, format, KHAOZ_GPU_TEXTURE_RENDER_TARGET);
            require_limits(attachment.blend_enabled <= 1);
            if (attachment.blend_enabled != 0 && !owner.supports_color_blend(format)) {
                khaoz_gpu_refusal details{};
                details.reason = abi_u32(KHAOZ_GPU_REASON_PIPELINE_COLOR_BLEND);
                details.invalid_value = attachment.format;
                details.binding = static_cast<uint32_t>(colors.size());
                throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "The color attachment does not support blending"};
            }
            const VkPipelineColorBlendAttachmentState blend{attachment.blend_enabled,
                                                            blend_factor(attachment.source_color),
                                                            blend_factor(attachment.destination_color),
                                                            blend_operation(attachment.color_operation),
                                                            blend_factor(attachment.source_alpha),
                                                            blend_factor(attachment.destination_alpha),
                                                            blend_operation(attachment.alpha_operation),
                                                            all_channels};
            if (!blends.empty() && owner.enabled_features.independentBlend == VK_FALSE) {
                require_state(same_blend(blends.front(), blend), KHAOZ_GPU_PIPELINE_FIELD_INDEPENDENT_BLEND);
            }
            colors.push_back(format);
            blends.push_back(blend);
        }
    }

    void require_support(const device& owner, VkFormat format, khaoz_gpu_texture_usage usage) const {
        const VkImageCreateInfo request{
            .sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO,
            .pNext = nullptr,
            .flags = 0,
            .imageType = VK_IMAGE_TYPE_2D,
            .format = format,
            .extent = {1, 1, 1},
            .mipLevels = 1,
            .arrayLayers = 1,
            .samples = sample_count,
            .tiling = VK_IMAGE_TILING_OPTIMAL,
            .usage = texture_image_usage(abi_u32(usage)),
            .sharingMode = VK_SHARING_MODE_EXCLUSIVE,
            .queueFamilyIndexCount = 0,
            .pQueueFamilyIndices = nullptr,
            .initialLayout = VK_IMAGE_LAYOUT_UNDEFINED,
        };
        owner.require_image_support(request);
    }

    static bool same_blend(const VkPipelineColorBlendAttachmentState& a, const VkPipelineColorBlendAttachmentState& b) {
        return a.blendEnable == b.blendEnable && a.srcColorBlendFactor == b.srcColorBlendFactor &&
               a.dstColorBlendFactor == b.dstColorBlendFactor && a.colorBlendOp == b.colorBlendOp &&
               a.srcAlphaBlendFactor == b.srcAlphaBlendFactor && a.dstAlphaBlendFactor == b.dstAlphaBlendFactor &&
               a.alphaBlendOp == b.alphaBlendOp;
    }
};

VkPipelineRasterizationStateCreateInfo raster(const device& owner, const khaoz_gpu_graphics_pipeline_desc& desc) {
    auto state =
        info<VkPipelineRasterizationStateCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO);
    require_limits(desc.depth_clip <= 1);
    state.depthClampEnable = desc.depth_clip == 0;
    require_state(state.depthClampEnable == VK_FALSE || owner.enabled_features.depthClamp != VK_FALSE,
                  KHAOZ_GPU_PIPELINE_FIELD_DEPTH_CLAMP);
    state.polygonMode =
        select(desc.fill, KHAOZ_GPU_PIPELINE_FIELD_FILL, std::array{VK_POLYGON_MODE_FILL, VK_POLYGON_MODE_LINE});
    require_state(state.polygonMode == VK_POLYGON_MODE_FILL || owner.enabled_features.fillModeNonSolid != VK_FALSE,
                  KHAOZ_GPU_PIPELINE_FIELD_FILL);
    state.cullMode = select(desc.cull, KHAOZ_GPU_PIPELINE_FIELD_CULL,
                            std::array{VK_CULL_MODE_BACK_BIT, VK_CULL_MODE_FRONT_BIT, VK_CULL_MODE_NONE});
    state.frontFace = select(desc.front_face, KHAOZ_GPU_PIPELINE_FIELD_FRONT_FACE,
                             std::array{VK_FRONT_FACE_CLOCKWISE, VK_FRONT_FACE_COUNTER_CLOCKWISE});
    state.lineWidth = 1;
    return state;
}

VkPipelineShaderStageCreateInfo stage(VkShaderStageFlagBits kind, const shader_stage& code) {
    return {.sType = VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
            .pNext = nullptr,
            .flags = 0,
            .stage = kind,
            .module = code.module,
            .pName = code.entry_point.c_str(),
            .pSpecializationInfo = nullptr};
}

} // namespace

std::shared_ptr<graphics_pipeline> create_graphics_pipeline(device& owner, const shader_program& program,
                                                            pipeline_set_layouts sets,
                                                            const khaoz_gpu_graphics_pipeline_desc& desc) {
    const auto& limits = owner.physical.properties.limits;
    const vertex_input vertices(limits, desc);
    const outputs targets(owner, desc);
    const auto rasterization = raster(owner, desc);
    const std::array stages{stage(VK_SHADER_STAGE_VERTEX_BIT, program.vertex),
                            stage(VK_SHADER_STAGE_FRAGMENT_BIT, program.fragment)};

    auto vertex = info<VkPipelineVertexInputStateCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO);
    vertex.vertexBindingDescriptionCount = static_cast<uint32_t>(vertices.bindings.size());
    vertex.pVertexBindingDescriptions = vertices.bindings.data();
    vertex.vertexAttributeDescriptionCount = static_cast<uint32_t>(vertices.attributes.size());
    vertex.pVertexAttributeDescriptions = vertices.attributes.data();

    auto assembly =
        info<VkPipelineInputAssemblyStateCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO);
    assembly.topology = select(desc.topology, KHAOZ_GPU_PIPELINE_FIELD_TOPOLOGY,
                               std::array{VK_PRIMITIVE_TOPOLOGY_TRIANGLE_LIST, VK_PRIMITIVE_TOPOLOGY_TRIANGLE_STRIP,
                                          VK_PRIMITIVE_TOPOLOGY_LINE_LIST, VK_PRIMITIVE_TOPOLOGY_LINE_STRIP,
                                          VK_PRIMITIVE_TOPOLOGY_POINT_LIST});
    auto viewport = info<VkPipelineViewportStateCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO);
    viewport.viewportCount = viewport.scissorCount = 1;
    const VkPipelineMultisampleStateCreateInfo multisample{
        .sType = VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO,
        .pNext = nullptr,
        .flags = 0,
        .rasterizationSamples = targets.sample_count,
        .sampleShadingEnable = VK_FALSE,
        .minSampleShading = 0,
        .pSampleMask = nullptr,
        .alphaToCoverageEnable = VK_FALSE,
        .alphaToOneEnable = VK_FALSE,
    };

    auto depth =
        info<VkPipelineDepthStencilStateCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_DEPTH_STENCIL_STATE_CREATE_INFO);
    require_limits(desc.depth_test <= 1 && desc.depth_write <= 1);
    depth.depthTestEnable = desc.depth_test;
    depth.depthWriteEnable = desc.depth_write;
    depth.depthCompareOp =
        select(desc.depth_compare, KHAOZ_GPU_PIPELINE_FIELD_COMPARE,
               std::array{VK_COMPARE_OP_NEVER, VK_COMPARE_OP_LESS, VK_COMPARE_OP_EQUAL, VK_COMPARE_OP_LESS_OR_EQUAL,
                          VK_COMPARE_OP_GREATER, VK_COMPARE_OP_NOT_EQUAL, VK_COMPARE_OP_GREATER_OR_EQUAL,
                          VK_COMPARE_OP_ALWAYS});

    auto blend = info<VkPipelineColorBlendStateCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO);
    blend.attachmentCount = static_cast<uint32_t>(targets.blends.size());
    blend.pAttachments = targets.blends.data();
    std::ranges::copy(desc.blend_constant, blend.blendConstants);

    constexpr std::array states{VK_DYNAMIC_STATE_VIEWPORT, VK_DYNAMIC_STATE_SCISSOR};
    auto dynamic = info<VkPipelineDynamicStateCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO);
    dynamic.dynamicStateCount = static_cast<uint32_t>(states.size());
    dynamic.pDynamicStates = states.data();

    auto formats = info<VkPipelineRenderingCreateInfo>(VK_STRUCTURE_TYPE_PIPELINE_RENDERING_CREATE_INFO);
    formats.colorAttachmentCount = static_cast<uint32_t>(targets.colors.size());
    formats.pColorAttachmentFormats = targets.colors.data();
    formats.depthAttachmentFormat = targets.depth;
    formats.stencilAttachmentFormat = targets.stencil;

    graphics_pipeline_outputs output;
    for (const auto& attribute : vertices.attributes)
        output.vertex_slots.push_back(attribute.binding);
    std::ranges::sort(output.vertex_slots);
    const auto duplicates = std::ranges::unique(output.vertex_slots);
    output.vertex_slots.erase(duplicates.begin(), duplicates.end());
    if (desc.has_depth != 0)
        output.depth = desc.depth_format;
    for (const auto& color : std::span(desc.colors, desc.color_count))
        output.colors.push_back(color.format);

    auto layout = owner.pipeline_layouts.get_or_create(std::move(sets));
    auto create = info<VkGraphicsPipelineCreateInfo>(VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO);
    create.pNext = &formats;
    create.stageCount = static_cast<uint32_t>(stages.size());
    create.pStages = stages.data();
    create.pVertexInputState = &vertex;
    create.pInputAssemblyState = &assembly;
    create.pViewportState = &viewport;
    create.pRasterizationState = &rasterization;
    create.pMultisampleState = &multisample;
    create.pDepthStencilState = &depth;
    create.pColorBlendState = &blend;
    create.pDynamicState = &dynamic;
    create.layout = layout->handle;
    return owner.pipelines.compile(std::move(layout), create, std::move(output));
}

} // namespace khaoz::vulkan
