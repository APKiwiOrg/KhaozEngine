#pragma once

#include "admission.hpp"
#include "catalog.hpp"

#include <set>

namespace khaoz::worlddata::tiles {

struct region_change {
    region_coord coord;
    khaoz_tiles_region_state state;
    change_cause cause;
    bool arrived;
    std::optional<region_block> body;
    nullable_manifest_text hash;
};

struct world_changes {
    std::optional<manifest> header;
    std::optional<manifest> foliage, clearance;
    std::optional<std::vector<std::optional<manifest_marker>>> index;
    block_action catalog_action = block_action::keep;
    std::optional<catalog_block> catalogs;
    std::vector<region_change> regions;
    std::set<block_key> changed_regions;
};

/// Validates the records and shares their immutable blocks without inspecting their values.
[[nodiscard]] khaoz_status read_handover(const version& base, const khaoz_tiles_handover& handover,
                                         world_changes& changes, refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
