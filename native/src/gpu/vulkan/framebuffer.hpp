#pragma once

#include "vulkan.hpp"

#include <memory>
#include <optional>

namespace khaoz::vulkan {

class texture;
struct presentation_frame;

struct framebuffer {
    std::vector<std::shared_ptr<const texture>> colors;
    std::shared_ptr<const texture> depth;
    VkExtent2D extent{};
    uint32_t sample_count{};
    std::shared_ptr<const presentation_frame> presentation;

    size_t color_count() const noexcept { return presentation != nullptr ? 1 : colors.size(); }
    uint32_t color_format(size_t index) const noexcept;
    uint32_t depth_format() const noexcept;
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
