#pragma once

#include <vulkan/vulkan.h>

namespace khaoz::vulkan {

inline constexpr char portability_subset_extension[] = "VK_KHR_portability_subset";
inline constexpr auto portability_subset_features_type = static_cast<VkStructureType>(1000163000);
inline constexpr auto portability_subset_properties_type = static_cast<VkStructureType>(1000163001);

// The vendored core Vulkan headers omit the beta portability subset structures.
struct portability_subset_features {
    VkStructureType sType = portability_subset_features_type;
    void* pNext{};
    VkBool32 constantAlphaColorBlendFactors{};
    VkBool32 events{};
    VkBool32 imageViewFormatReinterpretation{};
    VkBool32 imageViewFormatSwizzle{};
    VkBool32 imageView2DOn3DImage{};
    VkBool32 multisampleArrayImage{};
    VkBool32 mutableComparisonSamplers{};
    VkBool32 pointPolygons{};
    VkBool32 samplerMipLodBias{};
    VkBool32 separateStencilMaskRef{};
    VkBool32 shaderSampleRateInterpolationFunctions{};
    VkBool32 tessellationIsolines{};
    VkBool32 tessellationPointMode{};
    VkBool32 triangleFans{};
    VkBool32 vertexAttributeAccessBeyondStride{};
};

struct portability_subset_properties {
    VkStructureType sType = portability_subset_properties_type;
    void* pNext{};
    uint32_t min_vertex_input_binding_stride_alignment{};
};

} // namespace khaoz::vulkan
