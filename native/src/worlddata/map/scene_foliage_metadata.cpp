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

foliage_bounds foliage_floor_box(const fp::FpScope& scope, const ground_frame& frame, lattice_rect cells,
                                 const effective_transform& pose) {
    const resource_pose world(pose);
    const auto corner = [&](std::int64_t x, std::int64_t z) {
        exact_xz local{};
        require(frame_world(frame, {x, z, 1}, local));
        const auto point = scene_value(world.point(scope, {local.x, {}, local.z}));
        return exact_xz{point.x, point.z};
    };
    const auto first = corner(cells.min_x, cells.min_z);
    membership_rect bounds{first, first};
    for (const auto point :
         {corner(cells.min_x, cells.max_z), corner(cells.max_x, cells.min_z), corner(cells.max_x, cells.max_z)}) {
        bounds.minimum.x = std::min(bounds.minimum.x, point.x);
        bounds.minimum.z = std::min(bounds.minimum.z, point.z);
        bounds.maximum.x = std::max(bounds.maximum.x, point.x);
        bounds.maximum.z = std::max(bounds.maximum.z, point.z);
    }
    return foliage_envelope(scope, bounds);
}

space_scope foliage_seat(const fp::FpScope& scope, const effective_transform& pose, space_query_limits limits) {
    const auto point = scene_value(resource_pose(pose).point(scope, {}));
    const auto x = point.x.to_single();
    const auto z = point.z.to_single();
    const auto frame = foliage_frame(x, z);
    const auto dx = x - static_cast<float>(frame.x) * frame_grid;
    const auto dz = z - static_cast<float>(frame.z) * frame_grid;
    return {frame, {dx - seat_reach, dz - seat_reach}, {dx + seat_reach, dz + seat_reach}, {}, {}, foliage_roles, {},
            limits};
}

const effective_transform* scene_foliage_metadata::floor_pose(std::string_view id) const noexcept {
    const auto found = poses_.find(id);
    return found == poses_.end() ? nullptr : &found->second;
}

void foliage_floor_search::add(const foliage_floor& floor, const effective_transform* pose) {
    if (!seen_.try_emplace(floor.id, floor).second)
        return;
    effective_surface surface{};
    surface.ground.id = floor.id;
    surface.ground.frame = floor.frame;
    if (pose)
        surface.pose = space_pose{pose->x, pose->y, pose->z, pose->yaw_radians, pose->scale};
    const auto unit = surface.ground.frame.lattice.cell_unit_metres;
    exact_value exact_unit{};
    require(exact_value::make(unit.numerator, unit.denominator, exact_unit));
    cell_ = std::max(cell_, exact_unit.to_double(scope_) * (pose ? pose->scale : 1.0));
    if (!reach_.include(scope_, surface))
        throw not_exact(exact_status::overflow);
}

bool foliage_floor_search::widen() {
    if (seen_.size() == counted_)
        return false;
    counted_ = seen_.size();
    clearance_ = reach_.distance(layer_.edge_fade);
    padding_ = 3.0 * cell_ + clearance_ + 0.01;
    return true;
}

foliage_floor_window foliage_floor_search::finish() {
    foliage_floor_window result;
    result.cell = cell_;
    result.clearance = clearance_;
    result.floors.reserve(seen_.size());
    for (const auto& [id, floor] : seen_)
        result.floors.push_back(floor);
    return result;
}

foliage_floor_window scene_foliage_metadata::floors_for(const fp::FpScope& scope, const foliage::layer& layer,
                                                        foliage::coord chunk) const {
    scene_foliage_index::growing_query floors(floor_index_, foliage_chunk_bounds(scope, layer, chunk));
    foliage_floor_search search(scope, layer);
    do {
        for (const auto hit : floors.expand(search.padding()))
            search.add(floors_[hit], floor_pose(floors_[hit].id));
    } while (search.widen());
    return search.finish();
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
    return foliage_seat(scope, pose->second, limits);
}

std::span<const scene_dependency_key> scene_foliage_metadata::owners_of(std::string_view layer) const noexcept {
    const auto found = layers_.find(layer);
    return found == layers_.end() ? std::span<const scene_dependency_key>() : std::span(found->second.owners);
}

const foliage_owner_support* scene_foliage_metadata::support_of(std::string_view layer,
                                                                scene_dependency_key owner) const noexcept {
    const auto found = layers_.find(layer);
    if (found == layers_.end())
        return nullptr;
    const auto support = found->second.supports.find(owner);
    return support == found->second.supports.end() ? nullptr : &support->second;
}

std::optional<std::size_t> scene_foliage_metadata::mask_candidates(std::string_view layer,
                                                                   foliage_bounds rectangle) const {
    const auto found = layers_.find(layer);
    return found == layers_.end() ? 0 : found->second.mask_index.query(rectangle).candidates;
}

std::optional<std::size_t> scene_foliage_metadata::placement_candidates(foliage_bounds rectangle) const {
    return placement_index_.query(rectangle).candidates;
}

} // namespace khaoz::worlddata::map
