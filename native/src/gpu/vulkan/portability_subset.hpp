#pragma once

#include <vulkan/vulkan.h>

namespace khaoz::vulkan {

inline constexpr char portability_subset_extension[] = "VK_KHR_portability_subset";
inline constexpr auto portability_subset_properties_type = static_cast<VkStructureType>(1000163001);

// The vendored core Vulkan headers omit the beta portability property declaration.
struct portability_subset_properties {
    VkStructureType sType = portability_subset_properties_type;
    void* pNext{};
    uint32_t min_vertex_input_binding_stride_alignment{};
};

} // namespace khaoz::vulkan
