#pragma once

#include "khaoz/khaoz_render.h"

#include <span>
#include <string_view>

namespace khaoz::render {

struct prepared_frame;

struct frame_feature_rule {
    khaoz_render_feature feature;
    bool (*implied_by)(const prepared_frame&) noexcept {};
    std::string_view producer{};
    bool (*available_for)(const prepared_frame&) noexcept {};
};

uint32_t first_unported_feature(const prepared_frame& frame, std::span<const frame_feature_rule> rules) noexcept;

} // namespace khaoz::render
