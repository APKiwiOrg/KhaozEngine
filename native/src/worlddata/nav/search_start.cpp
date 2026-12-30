#include "search.hpp"

#include <limits>

namespace khaoz::worlddata::nav {

void ground_search::begin_snap() {
    phase_ = search_phase::snap;
    if (!plain_)
        return;
    const auto point = endpoint_ == 0 ? request_.start : request_.goal.anchor;
    const auto& layer = *view_.owner->layer_at(endpoint_layers_[endpoint_]);
    if (rings_.emplace(layer, ground_point{point.x, point.z}, snap_reach{request_.radius, request_.snap_radius}).done())
        finish();
}

uint64_t ground_search::snap(uint64_t most) {
    const auto point = endpoint_ == 0 ? request_.start : request_.goal.anchor;
    const auto layer_id = endpoint_layers_[endpoint_];
    if (!plain_ || !rings_) {
        const auto cell = view_.owner->kind == map_kind::guarded ? guarded_cell(point, layer_id)
                                                                 : snapped(point, layer_id, endpoint_ == 0);
        if (cell)
            arrive(*cell);
        else
            finish();
        return 1;
    }
    const auto taken = rings_->step(most);
    if (!rings_->done())
        return taken;
    if (!rings_->found()) {
        finish();
        return taken;
    }
    // Only a goal whose own cell won keeps its exact position.
    const auto place = endpoint_ != 0 && rings_->own_cell() ? ground_point{point.x, point.z} : rings_->center();
    (endpoint_ == 0 ? start_point_ : goal_point_) = place;
    const auto cell = view_.owner->layer_at(layer_id)->managed_cell_of(place.x, place.z);
    arrive({layer_id, cell.x, cell.z});
    return taken;
}

std::optional<node> ground_search::snapped(khaoz_nav_vector point, int32_t layer_id, bool inside) const noexcept {
    const auto& layer = *view_.owner->layer_at(layer_id);
    const auto cell = layer.cell_of(point.x, point.z);
    if (!cell || !allowed({layer_id, cell->x, cell->z}))
        return std::nullopt;
    const auto center = layer.feet(cell->x, cell->z);
    // Far from the origin a center can round into the next cell. A goal may then lie outside, and the search still
    // gives the way to the closest cell. A start must stay inside.
    const auto resolved = layer.unbounded_cell_of(center.x, center.z);
    if (!resolved || (inside && !layer.contains(resolved->x, resolved->z)))
        return std::nullopt;
    return node{layer_id, resolved->x, resolved->z};
}

std::optional<node> ground_search::guarded_cell(khaoz_nav_vector point, int32_t layer_id) const noexcept {
    const auto& layer = *view_.owner->layer_at(layer_id);
    const auto cell = layer.managed_cell_of(point.x, point.z);
    if (!allowed({layer_id, cell.x, cell.z}))
        return std::nullopt;
    const auto center = layer.center(cell.x, cell.z);
    const auto resolved = layer.managed_cell_of(center.x, center.z);
    return node{layer_id, resolved.x, resolved.z};
}

// The managed search numbers the cells of all layers in one row, so a cell outside its grid names another one.
std::optional<node> ground_search::indexed_cell(node cell) const noexcept {
    const auto& layers = view_.owner->layers;
    const auto index = static_cast<int32_t>(
        static_cast<uint32_t>(grid(cell).key(0, 0)) +
        static_cast<uint32_t>(cell.z) * static_cast<uint32_t>(grid(cell).grid.width) + static_cast<uint32_t>(cell.x));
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

std::optional<node> ground_search::start_cell(const view& selected, const search_request& request) noexcept {
    workspace_.reset();
    view_ = selected;
    request_ = request;
    // A goal of cells has no second endpoint, so only the start is probed.
    request_.goal = {};
    request_.goal.kind = goal_kind::cells;
    answer_ = {};
    plain_ = selected.owner->kind == map_kind::plain;
    if (selected.owner->layers.empty())
        return std::nullopt;
    begin_endpoints();
    while (phase_ == search_phase::layer)
        probe_layer();
    phase_ = search_phase::done;
    const auto layer_id = endpoint_layers_[0];
    const auto feet = request.start;
    if (selected.owner->kind == map_kind::baked)
        return snapped(feet, layer_id, true);
    if (selected.owner->kind == map_kind::guarded)
        return guarded_cell(feet, layer_id);
    const auto& layer = *selected.owner->layer_at(layer_id);
    endpoint_snap rings(layer, {feet.x, feet.z}, {request.radius, request.snap_radius});
    static_cast<void>(rings.step(std::numeric_limits<uint64_t>::max()));
    if (!rings.found())
        return std::nullopt;
    const auto center = rings.center();
    const auto cell = layer.managed_cell_of(center.x, center.z);
    return node{layer_id, cell.x, cell.z};
}

} // namespace khaoz::worlddata::nav
