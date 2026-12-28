#pragma once

#include "admission.hpp"
#include "catalog.hpp"

#include <set>

namespace khaoz::worlddata {
class document;
}

namespace khaoz::worlddata::tiles {

struct region_change {
    region_coord coord;
    khaoz_tiles_region_state state;
    change_cause cause;
    bool arrived;
    std::optional<region_block> body;
    nullable_manifest_text hash;
};

struct named_markers {
    decltype(manifest::markers) markers;
    decltype(manifest::marker_index) places;
};

struct world_changes {
    std::optional<manifest> header;
    std::optional<manifest> foliage, clearance;
    std::optional<named_markers> index;
    block_action catalog_action = block_action::keep;
    std::optional<catalog_block> catalogs;
    std::vector<region_change> regions;
    std::set<block_key> changed_regions;
};

[[nodiscard]] khaoz_status share_loaded_region(const khaoz_tiles_region_blocks& row, region_block& body);

/// Validates the records and shares their immutable blocks without inspecting their values.
[[nodiscard]] khaoz_status read_handover(const version& base, const khaoz_tiles_handover& handover,
                                         world_changes& changes, refusal_detail& refusal);

[[nodiscard]] khaoz_status prepare_world(document& owner, std::uint64_t lineage, const khaoz_tiles_handover& handover,
                                         khaoz_tiles_publication_info& info, khaoz_worldstore_lease_info& lease,
                                         refusal_detail& refusal);

[[nodiscard]] khaoz_tiles_publication_info publication_of(const version& snapshot, std::uint64_t lineage);

} // namespace khaoz::worlddata::tiles
