#pragma once

#include "foliage.hpp"
#include "ground_lattice.hpp"
#include "prefab_records.hpp"
#include "water_block.hpp"

namespace khaoz::worlddata::map {

class map_root;

using scene_bytes_result = lattice_result<std::int64_t>;

[[nodiscard]] scene_bytes_result scene_patch_bytes(const surface_patch_view& patch) noexcept;
[[nodiscard]] scene_bytes_result scene_patch_clone_bytes(const surface_patch_view& patch) noexcept;
[[nodiscard]] bool scene_patch_is_embedded(const map_root& root, const surface_patch& patch) noexcept;
[[nodiscard]] scene_bytes_result scene_child_bytes(const prefab_child& child) noexcept;
[[nodiscard]] scene_bytes_result scene_instance_bytes(const prefab_instance& instance) noexcept;
[[nodiscard]] scene_bytes_result scene_foliage_bytes(const foliage::layer& layer) noexcept;
[[nodiscard]] scene_bytes_result scene_water_bytes(const water_body& body) noexcept;

} // namespace khaoz::worlddata::map
