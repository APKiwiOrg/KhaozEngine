#include "water_cell_schedule.hpp"

#include "paint_clip.hpp"

#include "common/fp_scope.hpp"

#include <cmath>
#include <memory_resource>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

water_geometry::bounds box(water_exact_storage& storage, double min_x, double min_z, double max_x, double max_z) {
    return {{storage.from_double(min_x), storage.from_double(min_z)},
            {storage.from_double(max_x), storage.from_double(max_z)}};
}

water_effective_domain resolve(const fp::FpScope& fp, const water_body_input& input, water_pair_budget& pairs,
                               const water_work_limits& limits, scene_acquisition_admission::workspace* scene) {
    water_work_meter(limits, scene).charge_domain(input.authored.domain);
    exact_value level;
    if (exact_value::from_single(input.authored.surface_y, level) != exact_status::ok)
        throw paint::precision_error{};
    std::string transform;
    if (input.pose) {
        level = paint::take(input.pose->height(fp, level));
        transform = water_effective_manifest(fp, input.authored, input.pose->transform());
    }
    auto shape = compile_water_domain(fp, input.authored.domain, input.pose, pairs, *std::pmr::new_delete_resource());
    if (const auto* failed = std::get_if<water_domain_failure>(&shape)) {
        auto first = failed->findings.front();
        if (!first.has(refusal_field::entity_id))
            first.entity_id(input.authored.id);
        reject(first);
    }
    return {level, std::get<water_domain_shape>(std::move(shape)), std::move(transform)};
}

} // namespace

water_cell_schedule::water_cell_schedule(const fp::FpScope& fp, const water_body_input& input, water_pair_budget& pairs,
                                         const water_work_limits& limits, scene_acquisition_admission::workspace* scene)
    : body(&input), effective(resolve(fp, input, pairs, limits, scene)) {
    constexpr std::uint64_t row_bytes = 168;
    static_assert(sizeof(water_geometry::bounds) + sizeof(const water_convex_part*) <= row_bytes);
    std::size_t count = 0;
    for (auto& piece : effective.shape.pieces)
        count += piece.convex_parts(fp, pairs).size();
    if (scene)
        scene->reserve(row_bytes * count);
    parts.reserve(count);
    extents.reserve(count);
    for (auto& piece : effective.shape.pieces)
        for (const auto& part : piece.convex_parts(fp, pairs)) {
            parts.push_back(&part);
            extents.push_back(part.extent);
        }
    index.emplace(extents, scene);
}

std::vector<const water_convex_part*> water_cell_schedule::overlapping(const water_geometry::bounds& extent,
                                                                       water_pair_budget& pairs) const {
    if (!index)
        return {};
    const auto ranks = index->overlapping(extent, &pairs);
    std::vector<const water_convex_part*> result;
    result.reserve(ranks.size());
    for (const auto rank : ranks)
        result.push_back(parts[rank]);
    return result;
}

water_cell_source water_cell_schedule::source(std::span<const water_convex_part* const> candidates) const {
    return {*body, effective.level, effective.transform_digest, candidates};
}

void select_water_cell_schedule(water_cell_schedule& schedule, const scene_scope& scope, water_cell_grid grid,
                                water_pair_budget& pairs, std::int64_t& candidates,
                                scene_acquisition_admission::workspace* scene) {
    const fp::FpScope fp;
    auto& memory = *std::pmr::new_delete_resource();
    water_exact_storage storage(memory);
    const auto draw = scene_discovery_bounds(scope);
    const auto extent = box(storage, draw.min_x, draw.min_z, draw.max_x, draw.max_z);
    auto drawn = select_water_cells(schedule.parts, extent, grid, pairs, candidates, scene);
    schedule.draw_cells.assign(drawn.keys.begin(), drawn.keys.end());
    schedule.cells = std::move(drawn.keys);
    if (scope.motion_padding == 0)
        return;
    for (const auto address : drawn.first_seen) {
        water_exact_storage halo(memory);
        const auto cell = water_cell_extent(halo, grid, address);
        const auto min_x = cell.minimum.x.to_double(fp) - scope.motion_padding;
        const auto min_z = cell.minimum.z.to_double(fp) - scope.motion_padding;
        const auto max_x = cell.maximum.x.to_double(fp) + scope.motion_padding;
        const auto max_z = cell.maximum.z.to_double(fp) + scope.motion_padding;
        if (!std::isfinite(min_x) || !std::isfinite(min_z) || !std::isfinite(max_x) || !std::isfinite(max_z))
            throw paint::precision_error{};
        const auto neighbourhood = box(halo, min_x, min_z, max_x, max_z);
        const auto nearby = schedule.overlapping(neighbourhood, pairs);
        std::optional<scene_acquisition_admission::workspace> halo_work;
        if (scene)
            halo_work.emplace(scene->subscope());
        auto extras =
            select_water_cells(nearby, neighbourhood, grid, pairs, candidates, halo_work ? &*halo_work : nullptr);
        const auto before = schedule.cells.size();
        schedule.cells.merge(extras.keys);
        if (halo_work)
            halo_work->transfer_to(*scene, 80U * (schedule.cells.size() - before));
    }
}

} // namespace khaoz::worlddata::map
