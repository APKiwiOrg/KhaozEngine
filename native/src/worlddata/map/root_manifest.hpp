#pragma once

#include "map_root.hpp"
#include "root_surfaces.hpp"

#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::map {

/// What MapTiledFile reads from a manifest before it reads the values of the document.
struct manifest_index {
    std::int32_t scheme_version = 1;
    float sculpt_cell_size = 0.5F;
    std::vector<root_tile> tiles;
    std::vector<directory_page_ref> directory;
};

[[nodiscard]] manifest_index read_manifest_index(const json_value& root, const fp::FpScope& document_fp,
                                                 std::string_view source_path = {});
/// The refusals of the sculpt header, the surface index and the tile index, which follow the values.
void check_manifest_index(manifest_index& index, std::span<const surface_row> surfaces,
                          std::string_view source_directory, std::string_view source_path = {});

} // namespace khaoz::worlddata::map
