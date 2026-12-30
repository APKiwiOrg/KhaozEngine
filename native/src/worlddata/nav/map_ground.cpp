#include "map_ground.hpp"
#include "footprint_geometry.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::worlddata::nav {

bool layer_probe::step(const map_ground& ground, khaoz_nav_vector point) noexcept {
    const auto& layers = ground.owner().layers;
    const auto& layer = layers[static_cast<std::size_t>(layer_)];
    const auto& band = layer.grid;
    float height = std::numeric_limits<float>::quiet_NaN();
    if (by_ == by::surface && layer.has_surfaces) {
        const auto cell = layer.managed_cell_of(point.x, point.z);
        height = layer.cell(cell.x, cell.z).resting;
    } else if (by_ == by::band && point.y >= band.y_min && point.y <= band.y_max) {
        picked_ = layer_;
        return true;
    } else if (by_ == by::center && std::isfinite(band.y_min) && std::isfinite(band.y_max)) {
        height = (band.y_min + band.y_max) * 0.5F;
    }
    const float distance = std::abs(point.y - height);
    if (distance < distance_) {
        distance_ = distance;
        picked_ = layer_;
    }
    if (static_cast<std::size_t>(++layer_) != layers.size())
        return false;
    if (by_ == by::center || std::isfinite(distance_))
        return true;
    layer_ = 0;
    by_ = by_ == by::surface ? by::band : by::center;
    return false;
}

search_state map_ground::refusal(const search_request& request) const noexcept {
    const auto kind = request.goal.kind;
    if (!one_frame())
        return search_state::unsupported_frame;
    // Without a footprint nothing else judges a point, and a grid names a cell for any of them.
    if (baked_ && !finite(request.start))
        return search_state::invalid_start;
    if (!valid_goal(request.goal) && (baked_ || kind != goal_kind::point))
        return search_state::invalid_goal;
    const bool measured = kind != goal_kind::point && !(kind == goal_kind::cells && lists_cells());
    if (measured && std::ranges::any_of(owner().layers, [](const layer& grid) { return !grid.has_surfaces; }))
        return search_state::invalid_goal;
    return search_state::ready;
}

bool map_ground::measurable(khaoz_nav_vector feet) const noexcept { return baked_ || finite(feet); }

std::optional<node> map_ground::snapped(khaoz_nav_vector point, int32_t level, bool inside) const noexcept {
    if (!baked_)
        return guarded_cell(point, level);
    const auto& layer = grid({level, 0, 0});
    const auto cell = layer.cell_of(point.x, point.z);
    if (!cell || !allowed({level, cell->x, cell->z}))
        return std::nullopt;
    const auto center = layer.feet(cell->x, cell->z);
    // Far from the origin a center can round into the next cell. A goal may then lie outside, and the search still
    // gives the way to the closest cell. A start must stay inside.
    const auto resolved = layer.unbounded_cell_of(center.x, center.z);
    if (!resolved || (inside && !layer.contains(resolved->x, resolved->z)))
        return std::nullopt;
    return node{level, resolved->x, resolved->z};
}

std::optional<node> map_ground::guarded_cell(khaoz_nav_vector point, int32_t layer_id) const noexcept {
    const auto& layer = grid({layer_id, 0, 0});
    const auto cell = layer.managed_cell_of(point.x, point.z);
    if (!allowed({layer_id, cell.x, cell.z}))
        return std::nullopt;
    const auto center = layer.center(cell.x, cell.z);
    const auto resolved = layer.managed_cell_of(center.x, center.z);
    return node{layer_id, resolved.x, resolved.z};
}

endpoint_snap map_ground::rings(khaoz_nav_vector point, int32_t level, float distance) const noexcept {
    return {grid({level, 0, 0}), {point.x, point.z}, {radius_, distance}};
}

std::optional<node> map_ground::nearest_open(khaoz_nav_vector point, int32_t level, float distance) const noexcept {
    auto found = rings(point, level, distance);
    static_cast<void>(found.step(std::numeric_limits<uint64_t>::max()));
    if (!found.found())
        return std::nullopt;
    const auto center = found.center();
    const auto cell = grid({level, 0, 0}).managed_cell_of(center.x, center.z);
    return node{level, cell.x, cell.z};
}

// The cells of all layers are numbered in one row, so a cell outside its grid names another one.
std::optional<node> map_ground::searched_cell(node start) const noexcept {
    const auto& own = grid(start);
    if (own.contains(start.x, start.z))
        return start;
    const auto& layers = owner().layers;
    const auto index = static_cast<int32_t>(static_cast<uint32_t>(own.key(0, 0)) +
                                            static_cast<uint32_t>(start.z) * static_cast<uint32_t>(own.grid.width) +
                                            static_cast<uint32_t>(start.x));
    if (index < 0)
        return std::nullopt;
    const auto named = static_cast<cell_key>(index);
    for (std::size_t i = layers.size(); i-- > 0;) {
        const auto& layer = layers[i];
        if (named < layer.first_key)
            continue;
        const auto local = static_cast<int32_t>(named - layer.first_key);
        const node result{static_cast<int32_t>(i), local % layer.grid.width, local / layer.grid.width};
        return result.z < layer.grid.height ? std::optional(result) : std::nullopt;
    }
    return std::nullopt;
}

bool map_ground::stair(node from, node to) const noexcept {
    return std::ranges::any_of(owner().links(from), [&](const auto& link) {
        return link.kind == KHAOZ_NAV_LINK_STAIR && target(from, link) == to;
    });
}

std::optional<node> map_ground::walked(node from, direction step) const noexcept {
    const node to{from.layer, from.x + step.x, from.z + step.z};
    const bool stepped = (unsigned{owner().cell(from).exits} >> direction_to(step) & 1u) != 0;
    return stepped || stair(from, to) ? std::optional(to) : std::nullopt;
}

std::optional<khaoz_nav_vector> map_ground::resting_feet(node cell, ground_point place) const noexcept {
    const auto* layer = owner().layer_at(cell.layer);
    if (!layer || !std::isfinite(place.x) || !std::isfinite(place.z))
        return std::nullopt;
    const auto at = layer->cell_of(place.x, place.z);
    if (!at)
        return std::nullopt;
    const auto state = layer->cell(at->x, at->z);
    if (state.clearance == 0 || !std::isfinite(state.resting))
        return std::nullopt;
    return khaoz_nav_vector{place.x, state.resting, place.z};
}

double map_ground::world_bound(node from, const search_goal& goal, khaoz_nav_vector first_member) const noexcept {
    const auto scale = owner().bound->scale();
    if (scale == 0.0)
        return 0.0;
    const auto here = grid(from).center(from.x, from.z);
    if (goal.kind == goal_kind::point)
        return scale * world_distance(here, {first_member.x, first_member.z});
    // No member lies outside the square around the anchor, so the way to its edge bounds the way to all of them.
    const double dx = std::max(std::abs(static_cast<double>(here.x) - goal.anchor.x) - goal.extent, 0.0);
    const double dz = std::max(std::abs(static_cast<double>(here.z) - goal.anchor.z) - goal.extent, 0.0);
    return scale * std::sqrt(dx * dx + dz * dz);
}

} // namespace khaoz::worlddata::nav
