#include "placed_plants.hpp"

#include "asset_graph.hpp"
#include "placement_render_rows.hpp"
#include "plant_row_bounds.hpp"
#include "window_inputs.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

bool holds(const plant_model_extent& extent, const asset_bounds& box) noexcept {
    const auto &low = extent.minimum, &high = extent.maximum;
    return low.x <= box.minimum[0] && low.y <= box.minimum[1] && low.z <= box.minimum[2] && high.x >= box.maximum[0] &&
           high.y >= box.maximum[1] && high.z >= box.maximum[2];
}

/// The posed box in the map, with the padding and the allowance that the managed batch adds.
plant_box box_around(const plant_model_extent& extent, const tiles::world_matrix& transform, const plant_anchor& anchor,
                     fp::runtime_math math) {
    auto still = extent;
    still.motion_padding = 0;
    const std::array<const plant_model_extent*, 1> models{&still};
    constexpr std::array<std::int32_t, 1> first{0};
    const fp::FpScope scope;
    const auto local = plant_row_bounds(scope, {std::span(&transform, 1), first, models},
                                        render::animation::lanes::form_for(math.fused_steps));
    if (!local)
        throw window_refused(window_status::not_representable,
                             refusal(refusal_reason::geometry_not_representable).asset_id(extent.asset_id));
    constexpr double allowance = .0001;
    const double padding = extent.motion_padding + allowance;
    const auto low = [&](std::int64_t origin, double value) {
        return std::nextafter(static_cast<double>(origin) + value - padding, -std::numeric_limits<double>::infinity());
    };
    const auto high = [&](std::int64_t origin, double value) {
        return std::nextafter(static_cast<double>(origin) + value + padding, std::numeric_limits<double>::infinity());
    };
    return {low(anchor.x, local->min_x),  low(anchor.y, local->min_y),  low(anchor.z, local->min_z),
            high(anchor.x, local->max_x), high(anchor.y, local->max_y), high(anchor.z, local->max_z)};
}

} // namespace

bool plant_extent_fits(const asset_descriptor& asset, const plant_model_extent& extent,
                       double motion_padding) noexcept {
    return valid_plant_extent(extent) && extent.units_to_metres == asset.source_units_to_metres &&
           holds(extent, asset.render_bounds) && (!asset.lod_bounds || holds(extent, *asset.lod_bounds)) &&
           extent.motion_padding <= motion_padding;
}

plant_model require_plant_model(const plant_model_rules& rules, std::string_view id) {
    const auto* asset = rules.assets.find_asset(id);
    const auto extent = std::ranges::lower_bound(rules.extents, id, {}, &plant_model_extent::asset_id);
    if (asset == nullptr || extent == rules.extents.end() || extent->asset_id != id ||
        !plant_extent_fits(*asset, *extent, rules.motion_padding))
        throw window_refused(
            window_status::invalid,
            refusal(refusal_reason::asset_descriptor_mismatch).asset_id(id).operation("Foliage.Prepare"));
    return {*asset, *extent};
}

placed_plant make_placed_plant(const plant_model& model, const effective_resolved_placement& placement,
                               const effective_transform& pose, fp::runtime_math math) {
    const auto placed = make_placement_geometry(model.asset, pose);
    if (const auto* failed = std::get_if<refusal>(&placed))
        throw window_refused(window_status::not_representable,
                             refusal(*failed).placement_id(placement.id).asset_id(model.extent.asset_id));
    const auto& geometry = *std::get_if<placement_render_geometry>(&placed);
    tiles::world_matrix transform;
    for (std::size_t at = 0; at < geometry.matrix.size(); ++at)
        transform.rows[at / 4][at % 4] = geometry.matrix[at];
    const plant_anchor anchor{geometry.anchor.x, geometry.anchor.y, geometry.anchor.z};

    placed_plant plant;
    plant.columns.transforms.push_back(transform);
    plant.columns.ranks.push_back(0);
    plant.columns.model_indices.push_back(0);
    plant.columns.models.push_back(model.asset.id);
    const auto x = transform.rows[3][0], z = transform.rows[3][2];
    plant.summary.anchor = anchor;
    plant.summary.bounds = box_around(model.extent, transform, anchor, math);
    plant.summary.ranges.push_back({x, z, x, z});
    plant.summary.digest = plant_rows_digest({placement.id, true, anchor}, plant.columns);
    return plant;
}

} // namespace khaoz::worlddata::map
