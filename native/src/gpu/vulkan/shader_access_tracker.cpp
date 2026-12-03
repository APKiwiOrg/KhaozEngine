#include "shader_access_tracker.hpp"
#include "memory.hpp"
#include "resource_set.hpp"
#include "texture.hpp"

namespace khaoz::vulkan {

bool shader_access_tracker::needs_barrier(VkBuffer buffer, storage_access access) const {
    return written_buffers_.contains(buffer) || (access == storage_access::write && read_buffers_.contains(buffer));
}

bool shader_access_tracker::needs_barrier(VkImage image) const { return written_images_.contains(image); }

void shader_access_tracker::note_access(VkBuffer buffer, storage_access access) {
    (access == storage_access::write ? written_buffers_ : read_buffers_).insert(buffer);
}

void shader_access_tracker::note_access(VkImage image) { written_images_.insert(image); }

bool shader_access_tracker::needs_barrier(std::span<const graphics_set_binding> sets, VkPipelineBindPoint point) const {
    for (const auto& bound : sets) {
        if (bound.set == nullptr)
            continue;

        const auto& set = *bound.set;
        for (size_t i = 0; i < set.resources.size(); ++i) {
            const auto& binding = set.layout->bindings[i];
            if (binding.type == VK_DESCRIPTOR_TYPE_STORAGE_BUFFER) {
                const auto handle = std::get<bound_buffer>(set.resources[i]).target->handle;
                if (needs_barrier(handle, binding.writable ? storage_access::write : storage_access::read))
                    return true;
            }
            if (binding.type == VK_DESCRIPTOR_TYPE_STORAGE_IMAGE ||
                (binding.type == VK_DESCRIPTOR_TYPE_SAMPLED_IMAGE && point == VK_PIPELINE_BIND_POINT_COMPUTE)) {
                const auto handle = std::get<std::shared_ptr<texture>>(set.resources[i])->handle;
                if (needs_barrier(handle))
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
                note_access(handle, binding.writable ? storage_access::write : storage_access::read);
            } else if (binding.type == VK_DESCRIPTOR_TYPE_STORAGE_IMAGE) {
                note_access(std::get<std::shared_ptr<texture>>(set.resources[i])->handle);
            }
        }
    }
}

VkMemoryBarrier2 shader_access_tracker::dependency() noexcept {
    auto barrier = info<VkMemoryBarrier2>(VK_STRUCTURE_TYPE_MEMORY_BARRIER_2);
    barrier.srcStageMask = barrier.dstStageMask =
        VK_PIPELINE_STAGE_2_COMPUTE_SHADER_BIT | VK_PIPELINE_STAGE_2_ALL_GRAPHICS_BIT;
    barrier.srcAccessMask = VK_ACCESS_2_SHADER_WRITE_BIT;
    barrier.dstAccessMask = VK_ACCESS_2_SHADER_READ_BIT | VK_ACCESS_2_SHADER_WRITE_BIT;
    return barrier;
}

void shader_access_tracker::order(const VolkDeviceTable& api, VkCommandBuffer command) {
    const auto barrier = dependency();
    auto dependency = info<VkDependencyInfo>(VK_STRUCTURE_TYPE_DEPENDENCY_INFO);
    dependency.memoryBarrierCount = 1;
    dependency.pMemoryBarriers = &barrier;
    api.vkCmdPipelineBarrier2(command, &dependency);
    read_buffers_.clear();
    written_buffers_.clear();
    written_images_.clear();
}

} // namespace khaoz::vulkan
