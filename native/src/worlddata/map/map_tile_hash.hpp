#pragma once

#include "map_tile_content.hpp"

namespace khaoz::worlddata::map {

using map_hash_result = std::variant<std::string, refusal>;

[[nodiscard]] map_hash_result hash_map_tile(const map_tile_lists& lists) noexcept;

[[nodiscard]] std::optional<refusal> verify_map_tile_hash(const map_tile_content& tile, std::string_view hash,
                                                          std::string_view source, std::string_view path) noexcept;

} // namespace khaoz::worlddata::map
