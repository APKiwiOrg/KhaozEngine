#pragma once

#include "khaoz/khaoz_render.h"

#include <array>
#include <cstddef>
#include <span>

namespace khaoz::render {

struct ambient_occlusion_image {
    std::array<float, 40> frame{};
    bool requested{};
    bool valid{};
    bool draws{};

    void pack(const khaoz_render_ambient_occlusion& settings, const khaoz_render_frame_view& view,
              const khaoz_render_post_settings& post) noexcept;
    bool image(uint32_t kind, std::span<const std::byte>& bytes) const noexcept;
};

} // namespace khaoz::render
