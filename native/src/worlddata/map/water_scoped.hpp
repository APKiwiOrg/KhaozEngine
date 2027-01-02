#pragma once

#include "scene_acquisition.hpp"
#include "water_cell_leaf.hpp"
#include "water_cell_storage.hpp"
#include "water_scope_witness.hpp"

#include <limits>

namespace khaoz::worlddata::map {

struct water_scoped_request {
    scene_scope scope;
    float cell_size = 2;
    water_work_limits limits{};
    std::size_t slice_size = std::numeric_limits<std::size_t>::max();
    scene_acquisition_admission* admission = nullptr;
    water_dependency_provider dependency_provider = nullptr;
};

struct water_scoped_result {
    std::shared_ptr<const scene_acquisition_admission::retention> preparation;
    std::unique_ptr<water_cell_storage> storage;
    scoped_scene_status status = scoped_scene_status::invalid;
    water_scope_witnesses witness;
    std::vector<water_resource_cell> acquired;
    std::vector<std::size_t> visible;
    std::optional<refusal> finding;
    std::optional<refusal> capacity;
    std::string detail;
    std::int64_t candidates = 0;
    std::uint64_t pair_checks = 0;
    std::size_t peak_leaf_limb_bytes = 0;
};

[[nodiscard]] std::uint64_t water_scoped_inventory(const water_scoped_result& result) noexcept;

[[nodiscard]] water_scoped_result compile_water_scoped(const open_map& map, const scoped_scene& scene,
                                                       std::shared_ptr<const scene_witness> parent,
                                                       const water_scoped_request& request);

} // namespace khaoz::worlddata::map
