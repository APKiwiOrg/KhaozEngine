#pragma once

#include "placement_cells.hpp"
#include "scene_acquisition.hpp"

namespace khaoz::worlddata::map {

struct placement_cell_scene_result {
    scene_acquisition_result acquired;
    std::size_t reacquisitions = 0;
};

/// The selected window, its captured generation and complete cell snapshots may share retained resources.
[[nodiscard]] placement_cell_scene_result
acquire_placement_cell(scene_manifest manifest, const scoped_scene& window, const placement_cell_key& key,
                       scene_acquisition_admission* shared = nullptr) noexcept;

} // namespace khaoz::worlddata::map
