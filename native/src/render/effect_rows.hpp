#pragma once

#include "khaoz/khaoz_render.h"

#include <cstdint>
#include <optional>

namespace khaoz::render {

struct frame_packet;
struct effect_row_error {
    khaoz_render_block_kind block;
    khaoz_render_reason reason;
    uint32_t row;
    uint64_t expected;
    uint64_t actual;
};

[[nodiscard]] std::optional<effect_row_error> check_effect_rows(const frame_packet& packet,
                                                                bool settings_present) noexcept;

} // namespace khaoz::render
