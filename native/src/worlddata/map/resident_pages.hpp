#pragma once

#include "open_map.hpp"

#include <memory>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

/// The pages that a one-file map would have in a folder, with the patches of the root in their cells.
struct resident_pages {
    surface_storage_index index;
    /// In the order of the directory of the index.
    std::vector<std::shared_ptr<const directory_content>> directories;
};

/// MapSurfaceTiledStore.BuildResidentIndex, made once for each generation. Null for a tiled map.
[[nodiscard]] std::variant<std::shared_ptr<const resident_pages>, refusal>
resident_pages_of(const map_picture& picture) noexcept;

/// Everything that an index says about a patch out of the patch alone. Throws not_exact.
[[nodiscard]] surface_index_entry index_entry_of(const surface_patch_view& patch);

} // namespace khaoz::worlddata::map
