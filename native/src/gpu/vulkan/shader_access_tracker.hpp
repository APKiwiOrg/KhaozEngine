#pragma once

#include "graphics_draw_state.hpp"
#include "vulkan.hpp"

#include <span>
#include <unordered_set>

namespace khaoz::vulkan {

class shader_access_tracker {
  public:
    bool needs_barrier(std::span<const graphics_set_binding> sets, VkPipelineBindPoint point) const;
    void note_accesses(std::span<const graphics_set_binding> sets);
    void order(const VolkDeviceTable& api, VkCommandBuffer command);

  private:
    std::unordered_set<VkBuffer> read_buffers_;
    std::unordered_set<VkBuffer> written_buffers_;
    std::unordered_set<VkImage> written_images_;
};

} // namespace khaoz::vulkan
