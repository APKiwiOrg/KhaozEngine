#include "shader_access_tracker.hpp"
#include "memory.hpp"
#include "resource_set.hpp"
#include "texture.hpp"

namespace khaoz::vulkan {

bool shader_access_tracker::needs_barrier(std::span<const graphics_set_binding> sets, VkPipelineBindPoint point) const {
    for (const auto& bound : sets) {
        if (bound.set == nullptr)
            continue;

        const auto& set = *bound.set;
        for (size_t i = 0; i < set.resources.size(); ++i) {
            const auto& binding = set.layout->bindings[i];
            if (binding.type == VK_DESCRIPTOR_TYPE_STORAGE_BUFFER) {
                const auto handle = std::get<bound_buffer>(set.resources[i]).target->handle;
                if (written_buffers_.contains(handle) || (binding.writable && read_buffers_.contains(handle)))
                    return true;
            }
            if (binding.type == VK_DESCRIPTOR_TYPE_STORAGE_IMAGE ||
                (binding.type == VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE && point == VK_PIPELINE_BIND_POINT_COMPUTE)) {
                const auto handle = std::get<std::shared_ptr<texture>>(set.resources[i])->handle;
                if (written_images_.contains(handle))
                    return true;
            }
        }
    }
    return false;
}

void shader_access_tracker::note_accesses(std::span<const graphics_set_binding> sets) {
    for (const auto& bound : sets) {
        if (bound.set == nullptr)
            continue;

        const auto& set = *bound.set;
        for (size_t i = 0; i < set.resources.size(); ++i) {
            const auto& binding = set.layout->bindings[i];
            if (binding.type == VK_DESCRIPTOR_TYPE_STORAGE_BUFFER) {
                const auto handle = std::get<bound_buffer>(set.resources[i]).target->handle;
                (binding.writable ? written_buffers_ : read_buffers_).insert(handle);
            } else if (binding.type == VK_DESCRIPTOR_TYPE_STORAGE_IMAGE) {
                written_images_.insert(std::get<std::shared_ptr<texture>>(set.resources[i])->handle);
            }
        }
    }
}

void shader_access_tracker::order(const VolkDeviceTable& api, VkCommandBuffer command) {
    auto barrier = info<VkMemoryBarrier2>(VK_STRUCTURE_TYPE_MEMORY_BARRIER_2);
    barrier.srcStageMask = barrier.dstStageMask =
        VK_PIPELINE_STAGE_2_COMPUTE_SHADER_BIT | VK_PIPELINE_STAGE_2_ALL_GRAPHICS_BIT;
    barrier.srcAccessMask = VK_ACCESS_2_SHADER_WRITE_BIT;
    barrier.dstAccessMask = VK_ACCESS_2_SHADER_READ_BIT | VK_ACCESS_2_SHADER_WRITE_BIT;
    auto dependency = info<VkDependencyInfo>(VK_STRUCTURE_TYPE_DEPENDENCY_INFO);
    dependency.memoryBarrierCount = 1;
    dependency.pMemoryBarriers = &barrier;
    api.vkCmdPipelineBarrier2(command, &dependency);
    read_buffers_.clear();
    written_buffers_.clear();
    written_images_.clear();
}

} // namespace khaoz::vulkan
