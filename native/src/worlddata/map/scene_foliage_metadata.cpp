#include "scene_foliage_metadata.hpp"

#include "answer_errors.hpp"
#include "plant_raster.hpp"
#include "scene_capture_checks.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {
namespace {

constexpr std::array foliage_roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
constexpr float seat_reach = 2.0F;
constexpr float frame_grid = 128.0F;

std::int16_t frame_axis(float point) noexcept {
    const auto index = std::nearbyint(point / frame_grid);
    return static_cast<std::int16_t>(std::clamp(index, static_cast<float>(std::numeric_limits<std::int16_t>::min()),
                                                static_cast<float>(std::numeric_limits<std::int16_t>::max())));
}

std::vector<foliage_owner_bounds> bounds_of(std::span<const scene_dependency_key> owners,
                                            const scene_foliage_index& index) {
    std::vector<foliage_owner_bounds> rows;
    rows.reserve(owners.size());
    for (std::size_t at = 0; at < owners.size(); ++at)
        rows.push_back({owners[at], index.bounds()[at]});
    return rows;
}

} // namespace

float foliage_outward(double value, bool lower) {
    auto rounded = static_cast<float>(value);
    if (lower ? rounded > value : rounded < value)
        rounded = std::nextafter(rounded, lower ? -std::numeric_limits<float>::infinity()
                                                : std::numeric_limits<float>::infinity());
    if (!std::isfinite(rounded))
        throw not_exact(exact_status::overflow);
    return rounded;
}

foliage_bounds foliage_proxy(const fp::FpScope& scope, const effective_transform& pose, foliage::rect footprint,
                             std::optional<float> door) {
    foliage_bounds local{footprint.min_x, footprint.min_z, footprint.max_x, footprint.max_z};
    if (door)
        local = local.united({0, 0, 0, 0}).padded(*door);
    const auto [sine, cosine] = yaw_sin_cos(scope, pose.yaw_radians);
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    foliage_bounds bounds{infinity, infinity, -infinity, -infinity};
    for (const auto x : {local.min_x, local.max_x})
        for (const auto z : {local.min_z, local.max_z}) {
            const auto world_x = pose.x + (cosine * x + sine * z) * pose.scale;
            const auto world_z = pose.z + (-sine * x + cosine * z) * pose.scale;
            if (!std::isfinite(world_x) || !std::isfinite(world_z))
                throw not_exact(exact_status::overflow);
            const foliage_bounds point{world_x, world_z, world_x, world_z};
            bounds = bounds.united(point);
        }
    return bounds.envelope();
}

foliage_bounds foliage_chunk_bounds(const fp::FpScope& scope, const foliage::layer& layer, foliage::coord chunk) {
    plant_chunk_view view({0, 0});
    view.layer = &layer;
    view.chunk = chunk;
    const auto bounds = plant_chunk_rectangle(scope, view);
    if (!bounds)
        throw not_exact(exact_status::overflow);
    return {bounds->min_x, bounds->min_z, bounds->max_x, bounds->max_z};
}

membership_frame foliage_frame(float x, float z) noexcept { return {frame_axis(x), frame_axis(z)}; }

space_scope foliage_scope(foliage_bounds bounds, space_query_limits limits) {
    const auto x = static_cast<float>((bounds.min_x + bounds.max_x) / 2.0);
    const auto z = static_cast<float>((bounds.min_z + bounds.max_z) / 2.0);
    if (!std::isfinite(x) || !std::isfinite(z))
        throw not_exact(exact_status::overflow);
    const auto frame = foliage_frame(x, z);
    const auto anchor_x = static_cast<double>(frame.x) * frame_grid;
    const auto anchor_z = static_cast<double>(frame.z) * frame_grid;
    return {frame,
            {foliage_outward(bounds.min_x - anchor_x, true), foliage_outward(bounds.min_z - anchor_z, true)},
            {foliage_outward(bounds.max_x - anchor_x, false), foliage_outward(bounds.max_z - anchor_z, false)},
            {},
            {},
            foliage_roles,
            {},
            limits};
}

const effective_transform* scene_foliage_metadata::floor_pose(std::string_view id) const noexcept {
    const auto found = poses_.find(id);
    return found == poses_.end() ? nullptr : &found->second;
}

foliage_floor_window scene_foliage_metadata::floors_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                        foliage::coord chunk) const {
    const auto rect = foliage_chunk_bounds(scope, layer, chunk);
    scene_foliage_index::growing_query floors(floor_index_, rect);
    std::map<std::string_view, const foliage_floor*, ordinal_less> seen;
    foliage_floor_window result;
    plant_read_reach read_reach;
    double pad = 0.01;
    for (;;) {
        const auto previous = seen.size();
        for (const auto hit : floors.expand(pad)) {
            const auto& floor = floors_[hit];
            if (!seen.try_emplace(floor.id, &floor).second)
                continue;
            const auto* pose = floor_pose(floor.id);
            effective_surface surface{};
            surface.ground.id = floor.id;
            surface.ground.frame = floor.frame;
            if (pose)
                surface.pose = space_pose{pose->x, pose->y, pose->z, pose->yaw_radians, pose->scale};
            const auto unit = surface.ground.frame.lattice.cell_unit_metres;
            exact_value exact_unit{};
            require(exact_value::make(unit.numerator, unit.denominator, exact_unit));
            result.cell = std::max(result.cell, exact_unit.to_double(scope) * (pose ? pose->scale : 1.0));
            if (!read_reach.include(scope, surface))
                throw not_exact(exact_status::overflow);
        }
        if (seen.size() == previous)
            break;
        result.clearance = read_reach.distance(layer.edge_fade);
        pad = 3.0 * result.cell + result.clearance + 0.01;
    }
    result.floors.reserve(seen.size());
    for (const auto& [id, floor] : seen)
        result.floors.push_back(*floor);
    return result;
}

std::vector<scene_dependency_key> scene_foliage_metadata::owners_for(const fp::FpScope& scope,
                                                                     const foliage::layer& layer,
                                                                     membership_rect rectangle,
                                                                     const foliage_owner_queries* queries) const {
    const auto bounds = foliage_envelope(scope, rectangle);
    std::vector<scene_dependency_key> owners;
    const auto* placements = queries ? &queries->placements : nullptr;
    const auto* layer_owners = queries ? &queries->layer_owners : nullptr;
    for (const auto hit : placement_index_.query(bounds, placements).rows)
        owners.push_back(placements_[hit]);
    if (const auto found = layers_.find(layer.id); found != layers_.end()) {
        const auto& index = found->second;
        for (const auto hit : index.owner_index.query(bounds, layer_owners).rows) {
            const auto owner = index.owners[hit];
            owners.push_back(owner);
            if (const auto binding = index.supports.find(owner); binding != index.supports.end())
                owners.insert(owners.end(), binding->second.dependencies.begin(), binding->second.dependencies.end());
        }
    }
    return owners;
}

std::vector<foliage_owner_bounds> scene_foliage_metadata::placement_bounds() const {
    return bounds_of(placements_, placement_index_);
}

std::vector<foliage_owner_bounds> scene_foliage_metadata::owner_bounds(std::string_view layer) const {
    const auto found = layers_.find(layer);
    return found == layers_.end() ? std::vector<foliage_owner_bounds>{}
                                  : bounds_of(found->second.owners, found->second.owner_index);
}

std::size_t scene_foliage_metadata::max_layer_owner_rows() const noexcept {
    std::size_t count = 0;
    for (const auto& [id, layer] : layers_)
        count = std::max(count, layer.owners.size());
    return count;
}

std::optional<space_scope> scene_foliage_metadata::seat_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                            scene_dependency_key owner,
                                                            space_query_limits limits) const {
    const auto found = layers_.find(layer.id);
    if (found == layers_.end())
        return std::nullopt;
    const auto binding = found->second.supports.find(owner);
    const auto pose = exceptions_.find(owner);
    if (binding == found->second.supports.end() || !binding->second.has_seat || pose == exceptions_.end())
        return std::nullopt;
    const auto point = scene_value(resource_pose(pose->second).point(scope, {}));
    const auto x = point.x.to_single();
    const auto z = point.z.to_single();
    const auto frame = foliage_frame(x, z);
    const auto dx = x - static_cast<float>(frame.x) * frame_grid;
    const auto dz = z - static_cast<float>(frame.z) * frame_grid;
    return space_scope{
        frame, {dx - seat_reach, dz - seat_reach}, {dx + seat_reach, dz + seat_reach}, {}, {}, foliage_roles, {},
        limits};
}

std::size_t scene_foliage_metadata::mask_candidates(std::string_view layer, foliage_bounds rectangle) const {
    const auto found = layers_.find(layer);
    return found == layers_.end() ? 0 : found->second.mask_index.query(rectangle).candidates;
}

std::size_t scene_foliage_metadata::placement_candidates(foliage_bounds rectangle) const {
    return placement_index_.query(rectangle).candidates;
}

} // namespace khaoz::worlddata::map
