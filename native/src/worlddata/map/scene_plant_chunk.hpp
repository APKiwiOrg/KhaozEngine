#pragma once

#include "plant_instances.hpp"

namespace khaoz::worlddata::map {

class scene_foliage_kernel;

struct plant_columns {
    std::vector<tiles::world_matrix> transforms;
    std::vector<float3> positions;
    std::vector<float> ranks;
    std::vector<std::int32_t> model_indices;
    std::vector<std::int32_t> xs;
    std::vector<std::int32_t> zs;
    std::vector<std::int32_t> support_indices;
    std::vector<std::string> models;
    std::vector<std::string> supports;
};

struct scene_plant_batch {
    plant_status status{};
    std::optional<refusal_reason> refusal{};
    plant_columns columns{};
    plant_work work{};
    std::string digest{};
};

struct scene_plant_limits {
    plant_limits chunk{};
    std::int64_t bytes = 67'108'864;
    std::int32_t query_chunks = 64;
    scene_acquisition_admission* admission = nullptr;
};

[[nodiscard]] scene_plant_batch generate_scene_plant_chunk(const scene_foliage_kernel& kernel, std::string_view layer,
                                                           foliage::coord key, scene_plant_limits limits = {}) noexcept;

} // namespace khaoz::worlddata::map
