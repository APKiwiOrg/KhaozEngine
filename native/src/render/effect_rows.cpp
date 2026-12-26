#include "effect_rows.hpp"

#include "frame_packet.hpp"
#include "packet_rows.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>

namespace khaoz::render {

std::optional<effect_row_error> check_effect_rows(const frame_packet& packet, bool settings_present) noexcept {
    if ((!packet.display_billboards.empty() || !packet.beams.empty()) && !settings_present)
        return effect_row_error{KHAOZ_RENDER_BLOCK_EFFECT_SETTINGS, KHAOZ_RENDER_REASON_BLOCK_MISSING, 0, 1, 0};

    const auto count = packet_row_count<khaoz_render_display_billboard>(packet.display_billboards);
    for (std::size_t i = 0; i < count; ++i) {
        const auto row = packet_row<khaoz_render_display_billboard>(packet.display_billboards, i);
        if (row.additive > 1)
            return effect_row_error{KHAOZ_RENDER_BLOCK_DISPLAY_BILLBOARDS, KHAOZ_RENDER_REASON_EFFECT_BLEND,
                                    static_cast<uint32_t>(i), 1, row.additive};
    }
    return std::nullopt;
}

} // namespace khaoz::render
