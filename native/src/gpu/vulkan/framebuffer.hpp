#pragma once

#include "vulkan.hpp"

#include <memory>
#include <optional>

namespace khaoz::vulkan {

class texture;

struct framebuffer {
    std::vector<std::shared_ptr<const texture>> colors;
    std::shared_ptr<const texture> depth;
    VkExtent2D extent{};
    uint32_t sample_count{};
};

struct attachment_stores {
    uint64_t discard_color_mask{};
    bool discard_depth{};
    bool discard_stencil{};

    bool operator==(const attachment_stores&) const = default;
};

struct rendering_state {
    std::shared_ptr<const framebuffer> target;
    attachment_stores stores;
    std::vector<std::optional<VkClearColorValue>> colors;
    std::optional<float> depth;
    VkRect2D scissor{};
    bool viewport_dirty{};
    bool scissor_dirty{};
    bool active{};
};

} // namespace khaoz::vulkan
