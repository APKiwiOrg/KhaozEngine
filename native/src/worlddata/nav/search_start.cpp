#include "search.hpp"
#include "search_topology.hpp"

namespace khaoz::worlddata::nav {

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

std::optional<node> ground_search::start_cell(const view& selected, khaoz_nav_vector feet) noexcept {
    workspace_.reset();
    view_ = selected;
    request_ = {feet, {}, 0, false};
    // A goal of cells has no second endpoint, so only the start is probed.
    request_.goal.kind = goal_kind::cells;
    answer_ = {};
    phase_ = search_phase::done;
    if (!view_.owner->topology->shared_frame() || view_.owner->layers.empty())
        return std::nullopt;
    begin_endpoints();
    while (phase_ == search_phase::layer)
        probe_layer();
    phase_ = search_phase::done;
    return snapped(feet, endpoint_layers_[0], true);
}

} // namespace khaoz::worlddata::nav
