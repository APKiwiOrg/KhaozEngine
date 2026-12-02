#pragma once

#include "graphics_draw_state.hpp"
#include "vulkan.hpp"

#include <span>
#include <unordered_set>

namespace khaoz::vulkan {

enum class storage_access : uint8_t { read, write };

class shader_access_tracker {
  public:
    bool needs_barrier(std::span<const graphics_set_binding> sets, VkPipelineBindPoint point) const;
    bool needs_barrier(VkBuffer buffer, storage_access access) const;
    bool needs_barrier(VkImage image) const;
    void note_accesses(std::span<const graphics_set_binding> sets);
    void note_access(VkBuffer buffer, storage_access access);
    void note_access(VkImage image);
    void order(const VolkDeviceTable& api, VkCommandBuffer command);
    static VkMemoryBarrier2 dependency() noexcept;

  private:
    std::unordered_set<VkBuffer> read_buffers_;
    std::unordered_set<VkBuffer> written_buffers_;
    std::unordered_set<VkImage> written_images_;
};

} // namespace khaoz::vulkan
