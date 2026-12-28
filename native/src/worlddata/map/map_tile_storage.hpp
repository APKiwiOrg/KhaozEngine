#pragma once

#include "map_tile_validation.hpp"

#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

enum class surface_patch_status : std::uint8_t;

enum class map_tile_read_mode : std::uint8_t { checked, checked_with_hash, pinned };

using map_tile_storage_result = std::variant<map_tile_content, map_tile_failure>;
using map_tile_path_result = std::variant<std::filesystem::path, refusal>;

/// Resolves a tile by a validated lowercase digest and its signed coordinates.
[[nodiscard]] map_tile_path_result map_tile_path(std::string_view directory, map_tile_coord coord,
                                                 std::string_view digest) noexcept;

[[nodiscard]] refusal pinned_tile_unavailable(map_tile_coord coord, std::string_view digest,
                                              surface_patch_status status) noexcept;

/// Reads an entire tile snapshot and verifies its digest when requested or pinned.
[[nodiscard]] map_tile_storage_result read_map_tile(std::string_view directory, map_tile_coord coord,
                                                    std::string_view digest, map_tile_grid grid,
                                                    map_tile_read_mode mode = map_tile_read_mode::checked) noexcept;

} // namespace khaoz::worlddata::map
