#pragma once

#include "tiles_manifest_frame.hpp"
#include "worlddata/tiles/product_read.hpp"

#include <cstdint>
#include <optional>
#include <string_view>

namespace khaoz::worlddata::tiles::trace {

[[nodiscard]] inline std::optional<std::string_view> parameter_name(khaoz_tiles_outcome_parameter parameter) {
    switch (parameter) {
    case KHAOZ_TILES_PARAMETER_NONE:
        break;
    case KHAOZ_TILES_PARAMETER_PLANE:
        return "plane";
    case KHAOZ_TILES_PARAMETER_P:
        return "p";
    case KHAOZ_TILES_PARAMETER_AGENT_SIZE:
        return "agentSize";
    case KHAOZ_TILES_PARAMETER_D:
        return "d";
    case KHAOZ_TILES_PARAMETER_N:
        return "n";
    case KHAOZ_TILES_PARAMETER_MAX_RADIUS:
        return "maxRadius";
    case KHAOZ_TILES_PARAMETER_START:
        return "start";
    case KHAOZ_TILES_PARAMETER_PLANE_COUNT:
        return "planeCount";
    }
    return std::nullopt;
}

/// Adds the two fields that replace the product fields of a failed query. False means it succeeded and adds nothing.
[[nodiscard]] inline bool add_failure(manifest_frame& rows, const product_outcome& outcome) {
    if (!outcome.failed())
        return false;
    rows.number(900, field_type::u8, std::optional(static_cast<std::uint8_t>(outcome.kind)));
    rows.text(901, parameter_name(outcome.parameter));
    return true;
}

} // namespace khaoz::worlddata::tiles::trace
