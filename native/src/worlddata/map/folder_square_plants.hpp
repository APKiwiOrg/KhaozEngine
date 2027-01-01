#pragma once

#include "folder_pieces.hpp"

#include <string_view>

namespace khaoz::worlddata::map {

/// Reads a plant piece and checks that every chunk belongs to its advertised region.
[[nodiscard]] plants_piece read_region_plants(folder_bytes bytes, const folder_file& name, const file_ref& file,
                                              std::string_view map_id, const settings_layer& layer,
                                              folder_budget& budget);

} // namespace khaoz::worlddata::map
