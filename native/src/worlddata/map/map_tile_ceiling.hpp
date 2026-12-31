#pragma once

#include "content_digest.hpp"
#include "map_tile_storage.hpp"

#include <cstddef>
#include <string_view>

namespace khaoz::worlddata::map {

/// Reads a tile within its caller and format limits.
[[nodiscard]] map_tile_storage_result read_map_tile(std::string_view directory, map_tile_coord coord,
                                                    std::string_view digest, map_tile_grid grid,
                                                    map_tile_read_mode mode, std::size_t byte_ceiling) noexcept;

/// Reads a pinned tile within its caller and format limits.
[[nodiscard]] map_tile_storage_result read_pinned_tile(const map_root& root, std::string_view directory,
                                                       const root_tile& entry, std::size_t byte_ceiling) noexcept;

} // namespace khaoz::worlddata::map
