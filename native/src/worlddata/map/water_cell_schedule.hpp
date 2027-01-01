#pragma once

#include "scene_dependency_store.hpp"
#include "water_bounds_index.hpp"
#include "water_cell_leaf.hpp"

namespace khaoz::worlddata::map {

struct water_cell_schedule {
    water_cell_schedule(const fp::FpScope& fp, const water_body_input& input, water_pair_budget& pairs,
                        const water_work_limits& limits, scene_acquisition_admission::workspace* scene = nullptr);

    water_cell_schedule(const water_cell_schedule&) = delete;
    water_cell_schedule& operator=(const water_cell_schedule&) = delete;

    [[nodiscard]] std::vector<const water_convex_part*> overlapping(const water_geometry::bounds& extent,
                                                                    water_pair_budget& pairs) const;
    [[nodiscard]] water_cell_source source(std::span<const water_convex_part* const> parts) const;

    const water_body_input* body;
    water_effective_domain effective;
    std::vector<const water_convex_part*> parts;
    std::vector<water_geometry::bounds> extents;
    std::optional<water_bounds_index> index;
    std::vector<water_cell_address> draw_cells;
    std::set<water_cell_address> cells;
};

void select_water_cell_schedule(water_cell_schedule& schedule, const scene_scope& scope, water_cell_grid grid,
                                water_pair_budget& pairs, std::int64_t& candidates,
                                scene_acquisition_admission::workspace* scene = nullptr);

template <typename Visit>
bool run_water_cell_leaves(const fp::FpScope& fp, const open_map& map, const scoped_scene& scene,
                           const water_cell_schedule& schedule, water_cell_grid grid,
                           std::span<const water_cell_address> addresses, const water_work_limits& limits,
                           water_pair_budget& pairs, scene_acquisition_admission& admission, Visit visit,
                           scene_dependency_store* dependencies = nullptr,
                           water_dependency_provider provider = nullptr) {
    auto& memory = *std::pmr::new_delete_resource();
    for (const auto address : addresses) {
        water_exact_storage extent(memory);
        const auto overlap = schedule.overlapping(water_cell_extent(extent, grid, address), pairs);
        pairs.charge(overlap.size());
        auto leaf = prepare_water_cell(fp, map, scene, schedule.source(overlap), grid, address, limits, admission,
                                       dependencies, provider);
        if (leaf.selected && !visit(address, std::move(leaf)))
            return false;
    }
    return true;
}

} // namespace khaoz::worlddata::map
