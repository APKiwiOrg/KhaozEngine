#pragma once

#include "map_root.hpp"
#include "map_tile_hash.hpp"

#include <span>
#include <string_view>
#include <variant>

namespace khaoz::worlddata::map {

using world_hash_result = std::variant<std::string, no_digest, refusal>;

[[nodiscard]] map_hash_result compose_world_hash(std::string_view manifest, std::span<const root_tile> tiles) noexcept;
[[nodiscard]] world_hash_result hash_map_world(const map_root& root, root_form form) noexcept;

using map_tile_hashes_result = std::variant<std::vector<root_tile>, refusal>;
[[nodiscard]] map_tile_hashes_result hash_document_tiles(const map_root& root, const map_tile_lists& lists) noexcept;

} // namespace khaoz::worlddata::map
