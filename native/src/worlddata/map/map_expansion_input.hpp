#pragma once

#include "effective_authored.hpp"
#include "open_map.hpp"

namespace khaoz::worlddata::map {

struct map_expansion_patches {
    std::vector<patch_content_cell::content> payloads;
    std::vector<effective_authored_patch> rows;
};

struct map_expansion_input {
    explicit map_expansion_input(map_lease generation) : lease(std::move(generation)) {}

    map_lease lease;
    std::optional<map_tile_lists> whole;
    std::vector<tile_cell::content> tiles;
    std::shared_ptr<const map_expansion_patches> patches;
};

/// Borrows complete tiled content from the pinned generation, or uses the root's embedded patches.
[[nodiscard]] std::shared_ptr<const map_expansion_input> load_expansion_input(map_lease lease, bool partial);

} // namespace khaoz::worlddata::map
