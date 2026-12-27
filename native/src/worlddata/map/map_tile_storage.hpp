#pragma once

#include "map_tile_validation.hpp"

#include <cstddef>
#include <filesystem>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

inline constexpr std::size_t max_map_tile_bytes = 64 * 1024 * 1024;

enum class map_tile_read_mode { checked, pinned };

struct map_tile_failure {
    refusal first;
    map_tile_findings findings;
};

using map_tile_storage_result = std::variant<map_tile_content, map_tile_failure>;
using map_tile_path_result = std::variant<std::filesystem::path, refusal>;

/// Resolves a tile by a validated lowercase digest and its signed coordinates.
[[nodiscard]] map_tile_path_result map_tile_path(std::string_view directory, map_tile_coord coord,
                                                 std::string_view digest) noexcept;

/// Reads an entire tile snapshot and checks its canonical digest against the index.
[[nodiscard]] map_tile_storage_result read_map_tile(std::string_view directory, map_tile_coord coord,
                                                    std::string_view digest, map_tile_grid grid,
                                                    map_tile_read_mode mode = map_tile_read_mode::checked) noexcept;

} // namespace khaoz::worlddata::map
