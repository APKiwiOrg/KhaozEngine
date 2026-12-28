#pragma once

#include "vulkan.hpp"

#include <array>

namespace khaoz::vulkan {

inline constexpr VkAccessFlags2 shader_access =
    VK_ACCESS_2_UNIFORM_READ_BIT | VK_ACCESS_2_SHADER_STORAGE_READ_BIT | VK_ACCESS_2_SHADER_STORAGE_WRITE_BIT;
inline constexpr VkAccessFlags2 geometry_reads = VK_ACCESS_2_VERTEX_ATTRIBUTE_READ_BIT | VK_ACCESS_2_INDEX_READ_BIT;
inline constexpr auto storage_usage =
    gpu::abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_READ) | gpu::abi_u32(KHAOZ_GPU_BUFFER_STRUCTURED_WRITE);
inline constexpr VkPipelineStageFlags2 shader_stages =
    VK_PIPELINE_STAGE_2_COMPUTE_SHADER_BIT | VK_PIPELINE_STAGE_2_ALL_GRAPHICS_BIT;

struct copy_buffer_endpoint {
    VkBuffer handle;
    uint32_t usage;
};

struct buffer_copy_endpoints {
    copy_buffer_endpoint source;
    copy_buffer_endpoint target;
};

struct buffer_copy_dependencies {
    std::array<VkBufferMemoryBarrier2, 2> barriers;
    uint32_t count;
};

inline buffer_copy_dependencies prepare_buffer_copy(buffer_copy_endpoints endpoints, const VkBufferCopy& write) {
    constexpr auto bound_usage = gpu::abi_u32(KHAOZ_GPU_BUFFER_UNIFORM) | gpu::abi_u32(KHAOZ_GPU_BUFFER_VERTEX) |
                                 gpu::abi_u32(KHAOZ_GPU_BUFFER_INDEX) | storage_usage;

    auto access = info<VkBufferMemoryBarrier2>(VK_STRUCTURE_TYPE_BUFFER_MEMORY_BARRIER_2);
    access.srcStageMask = shader_stages;
    access.dstStageMask = VK_PIPELINE_STAGE_2_COPY_BIT;
    access.srcQueueFamilyIndex = access.dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED;
    access.size = write.size;

    buffer_copy_dependencies dependencies{};
    if ((endpoints.source.usage & storage_usage) != 0) {
        access.srcAccessMask = VK_ACCESS_2_SHADER_STORAGE_WRITE_BIT;
        access.dstAccessMask = VK_ACCESS_2_TRANSFER_READ_BIT;
        access.buffer = endpoints.source.handle;
        access.offset = write.srcOffset;
        dependencies.barriers[dependencies.count++] = access;
    }
    if ((endpoints.target.usage & bound_usage) != 0) {
        access.srcAccessMask = shader_access | geometry_reads;
        access.dstAccessMask = VK_ACCESS_2_TRANSFER_WRITE_BIT;
        access.buffer = endpoints.target.handle;
        access.offset = write.dstOffset;
        dependencies.barriers[dependencies.count++] = access;
    }
    return dependencies;
}

inline void order_memory(const VolkDeviceTable& api, VkCommandBuffer commands, const VkMemoryBarrier2& access) {
    auto dependency = info<VkDependencyInfo>(VK_STRUCTURE_TYPE_DEPENDENCY_INFO);
    dependency.memoryBarrierCount = 1;
    dependency.pMemoryBarriers = &access;
    api.vkCmdPipelineBarrier2(commands, &dependency);
}

inline void order_copies_after_shaders(const VolkDeviceTable& api, VkCommandBuffer commands) {
    auto access = info<VkMemoryBarrier2>(VK_STRUCTURE_TYPE_MEMORY_BARRIER_2);
    access.srcStageMask = shader_stages;
    access.srcAccessMask = shader_access | geometry_reads;
    access.dstStageMask = VK_PIPELINE_STAGE_2_COPY_BIT;
    access.dstAccessMask = VK_ACCESS_2_TRANSFER_WRITE_BIT;
    order_memory(api, commands, access);
}

inline void order_after_copies(const VolkDeviceTable& api, VkCommandBuffer commands) {
    auto access = info<VkMemoryBarrier2>(VK_STRUCTURE_TYPE_MEMORY_BARRIER_2);
    access.srcStageMask = VK_PIPELINE_STAGE_2_COPY_BIT;
    access.srcAccessMask = VK_ACCESS_2_TRANSFER_WRITE_BIT;
    access.dstStageMask = VK_PIPELINE_STAGE_2_COPY_BIT | VK_PIPELINE_STAGE_2_HOST_BIT | shader_stages;
    access.dstAccessMask = VK_ACCESS_2_TRANSFER_READ_BIT | VK_ACCESS_2_TRANSFER_WRITE_BIT | VK_ACCESS_2_HOST_READ_BIT |
                           shader_access | geometry_reads;
    order_memory(api, commands, access);
}

} // namespace khaoz::vulkan
