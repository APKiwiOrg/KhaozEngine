#pragma once

#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render {

struct distortion_images {
    using instance = std::array<float, 12>;
    std::array<float, 48> frame{};
    std::array<float, 4> apply{.04F, .05F, 0.0F, 0.0F};
    std::vector<instance> instances;
    uint32_t divisor{};

    void pack(const khaoz_render_frame_view& view, const khaoz_render_post_settings& post,
              const std::array<float, 16>& display, const khaoz_render_distortion_settings& settings,
              std::span<const std::byte> sprites);
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;
};

struct transition_history {
    int32_t width{};
    int32_t height{};
    uint32_t reset_generation{};
    bool hdr{};
    bool resolved{};
    bool frozen_active{};
    bool frozen_valid{};
};

struct transition_image {
    transition_history next;
    std::array<float, 4> uniform{};
    bool active{};
    bool supported{};
    bool draw{};
    bool capture{};

    void pack(const khaoz_render_frame_view& view, bool hdr, const khaoz_render_transition_settings& settings,
              const transition_history& previous) noexcept;
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;
};

} // namespace khaoz::render
