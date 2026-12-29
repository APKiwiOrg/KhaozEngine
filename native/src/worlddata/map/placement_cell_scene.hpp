#pragma once

#include "placement_cells.hpp"
#include "scene_acquisition.hpp"

namespace khaoz::worlddata::map {

struct placement_scene_usage {
    std::uint64_t retained_bytes = 0;
    std::int32_t patch_scopes = 0;
};

struct placement_cell_scene_result {
    scene_acquisition_result acquired;
    std::size_t reacquisitions = 0;
};

/// The selected window, its captured generation and complete cell snapshots may share retained resources.
[[nodiscard]] placement_cell_scene_result acquire_placement_cell(const open_map& map, const scoped_scene& window,
                                                                 const placement_cell_key& key,
                                                                 placement_scene_usage usage = {}) noexcept;

} // namespace khaoz::worlddata::map
