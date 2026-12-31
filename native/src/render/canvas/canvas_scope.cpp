#include "canvas_scope.hpp"

#include "canvas_quad_area.hpp"

#include <algorithm>

namespace khaoz::render::canvas {
namespace {

vector read_vector(const float* v) noexcept { return {v[0], v[1], v[2], v[3]}; }

bool bounded_transform(const transform& mapping) {
    return std::ranges::all_of(mapping.x, bounded) && std::ranges::all_of(mapping.y, bounded);
}

} // namespace

bool scope::read(const khaoz_canvas_row& row, uint32_t index) {
    const uint32_t flags = row.kind == KHAOZ_CANVAS_CLIP_BEGIN ? KHAOZ_CANVAS_SNAP : 0;
    if (row.kind >= KHAOZ_CANVAS_CLIP_BEGIN && row.kind <= KHAOZ_CANVAS_TRANSFORM_END && (row.flags & ~flags) != 0)
        throw input_failure{KHAOZ_CANVAS_REASON_FLAGS, index};
    switch (row.kind) {
    case KHAOZ_CANVAS_CLIP_BEGIN:
        push_clip(row, index);
        return true;
    case KHAOZ_CANVAS_CLIP_END:
        pop({.kind = KHAOZ_CANVAS_CLIP_BEGIN, .row = index});
        return true;
    case KHAOZ_CANVAS_TRANSFORM_BEGIN:
        push_transform(row, index);
        return true;
    case KHAOZ_CANVAS_TRANSFORM_END:
        pop({.kind = KHAOZ_CANVAS_TRANSFORM_BEGIN, .row = index});
        return true;
    default:
        return false;
    }
}

void scope::push(marker control) {
    if (depth_ == ancestors_.size())
        throw input_failure{KHAOZ_CANVAS_REASON_NESTING, control.row};
    ancestors_[depth_++] = current_;
    current_.kind = control.kind;
    current_.row = control.row;
}

void scope::pop(marker control) {
    if (depth_ == 0 || current_.kind != control.kind)
        throw input_failure{KHAOZ_CANVAS_REASON_SCOPE, control.row};
    current_ = ancestors_[--depth_];
}

void scope::finish() const {
    if (depth_ != 0)
        throw input_failure{KHAOZ_CANVAS_REASON_SCOPE, current_.row};
}

void scope::store_clip(const rounded_area& area) {
    const auto& [bounds, radii] = area;
    const auto previous = current_.clip_index;
    auto extent = has_area(bounds) ? current_.mapping.enclosing(bounds) : vector{};
    if (previous != 0)
        extent = intersect({current_.bounds, extent});
    current_.clip_is_rect =
        (previous == 0 || current_.clip_is_rect) && radii == vector{} && axis_aligned(current_.mapping);
    clips_.push_back({bounds, radii, current_.inverse, {previous, 0, 0, 0}});
    auto interior = clip_inner_bounds(current_.inverse, {bounds, radii});
    if (previous != 0)
        interior = intersect({interiors_[previous - 1], interior});
    interiors_.push_back(interior);
    current_.clip_index = static_cast<uint32_t>(clips_.size());
    current_.bounds = extent;
}

void scope::push_clip(const khaoz_canvas_row& row, uint32_t index) {
    push({.kind = row.kind, .row = index});
    instance item{};
    static_cast<void>(make_primitive(row, index, item));
    if (current_.hidden)
        return;
    if ((row.flags & KHAOZ_CANVAS_SNAP) != 0) {
        item.mapping = current_.mapping;
        item.inverse = current_.inverse;
        snap_primitive(item);
    }
    store_clip({.bounds = item.bounds, .radii = item.radii});
}

void scope::open_layer(const layer_control& control) {
    push({.kind = KHAOZ_CANVAS_LAYER_BEGIN, .row = control.row});
    if (current_.hidden || control.hidden) {
        current_.hidden = true;
        return;
    }
    const auto inverse = control.mapping.inverse();
    if (!inverse) {
        current_.hidden = true;
        return;
    }
    current_.mapping = control.mapping;
    current_.inverse = *inverse;
    if (control.isolated)
        current_.clip_index = 0;
    store_clip({.bounds = control.bounds, .radii = {}});
}

void scope::close_layer(uint32_t row) { pop({.kind = KHAOZ_CANVAS_LAYER_BEGIN, .row = row}); }

vector scope::visible_extent(vector target) const noexcept {
    return current_.clip_index != 0 ? intersect({target, current_.bounds}) : target;
}

void scope::push_transform(const khaoz_canvas_row& row, uint32_t index) {
    require_coordinates(row.extra, index);
    const transform mapping{read_vector(row.extra), read_vector(row.extra + 4)};
    push({.kind = row.kind, .row = index});
    if (current_.hidden)
        return;
    const auto combined = mapping.then(current_.mapping);
    if (!bounded_transform(combined))
        throw input_failure{KHAOZ_CANVAS_REASON_TRANSFORM, index};
    const auto inverse = combined.inverse();
    if (!inverse) {
        current_.hidden = true;
        return;
    }
    current_.mapping = combined;
    current_.inverse = *inverse;
}

void scope::place(instance& primitive) const { place(primitive, current_); }

void scope::place_device(instance& primitive) const {
    auto placement = current_;
    placement.mapping = {};
    placement.inverse = {};
    place(primitive, placement);
}

void scope::place(instance& primitive, const transform& motion, uint32_t row) const {
    auto placement = current_;
    placement.mapping = motion.then(placement.mapping);
    const auto inverse = placement.mapping.inverse();
    if (!inverse)
        throw input_failure{KHAOZ_CANVAS_REASON_TRANSFORM, row};
    placement.inverse = *inverse;
    place(primitive, placement);
}

void scope::place(instance& primitive, const level& placement) const {
    primitive.mapping = placement.mapping;
    primitive.inverse = placement.inverse;
    if ((primitive.meta[1] & KHAOZ_CANVAS_SNAP) != 0)
        snap_primitive(primitive);
    primitive.geometry = placement.mapping.enclosing(primitive.geometry);
    primitive.scope_meta[0] = placement.clip_index;
    if (placement.clip_index != 0) {
        const auto clipped = intersect({placement.bounds, primitive.geometry});
        if (placement.clip_is_rect && clipped == primitive.geometry)
            primitive.scope_meta[0] = 0;
        primitive.geometry = clipped;
        primitive.scope_meta[2] = placement.clip_is_rect && primitive.scope_meta[0] != 0;
    }
}

} // namespace khaoz::render::canvas
