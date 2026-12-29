#pragma once

#include "scene_plant_chunk.hpp"

namespace khaoz::worlddata::map {

struct scene_plant_area_row {
    foliage::coord key;
    scene_plant_batch batch;
};

struct scene_plant_area {
    plant_status status{};
    std::optional<refusal_reason> refusal{};
    std::vector<scene_plant_area_row> chunks{};
    plant_work work{};
};

[[nodiscard]] scene_plant_area query_scene_plants(const scene_foliage_kernel& kernel, std::string_view layer,
                                                  plant_rect area, scene_plant_limits limits = {}) noexcept;

} // namespace khaoz::worlddata::map
