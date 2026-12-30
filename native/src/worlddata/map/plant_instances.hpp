#pragma once

#include "plant_clearance.hpp"
#include "plant_scan.hpp"

#include "khaoz/worlddata/tiles_read.hpp"

#include <functional>
#include <string>

namespace khaoz::worlddata::map {

/// MapFoliageInstanceBuilder.Row. Support and model are places in the tables of the batch.
struct plant_instance {
    tiles::world_matrix transform;
    float3 position;
    float rank;
    std::int32_t x;
    std::int32_t z;
    std::int32_t support;
    std::int32_t model;
};

/// MapFoliageInstanceBatch of one chunk. A refused batch holds its status alone.
struct plant_batch {
    plant_status status = plant_status::complete;
    std::vector<plant_instance> instances;
    /// Both tables in the order the instances first name them.
    std::vector<std::string> models;
    std::vector<std::string> supports;
    std::optional<refusal_reason> refusal{};
};

/// One candidate, MapFoliageDecision. Its pointers and views end with the call that reports it.
struct plant_decision {
    std::int32_t x;
    std::int32_t z;
    plant_reason reason;
    const terrain::cover_decision& distribution;
    /// Null outside the area.
    const plant_surface_point* point;
    /// Null unless accepted.
    const plant_instance* instance;
};

class plant_retention;
class scene_plant_input;

struct plant_instance_options {
    bool cache_cells = true;
    plant_cell_metrics* cell_metrics = nullptr;
    plant_work* work = nullptr;
    scene_plant_input* inputs = nullptr;
    plant_retention* retention = nullptr;
    std::optional<plant_rect> clip{};
    bool cache_clearance = true;
    plant_clearance_work* clearance_work = nullptr;
};

/// Tests the affine instance basis with the managed Matrix4x4.Decompose acceptance rule.
[[nodiscard]] bool plant_basis_decomposes(const fp::FpScope& scope, const tiles::world_matrix& transform) noexcept;

/// MapFoliageDistribution.GenerateInstances. `observe` sees every candidate up to a refusal.
[[nodiscard]] plant_batch plant_instances(const fp::FpScope& scope, const plant_chunk_view& chunk,
                                          const std::function<void(const plant_decision&)>& observe = {},
                                          plant_instance_options options = {});

} // namespace khaoz::worlddata::map
