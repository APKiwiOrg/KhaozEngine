#include "canvas_scope.hpp"

#include <algorithm>

namespace khaoz::render::canvas {
namespace {

vector read_vector(const float* v) noexcept { return {v[0], v[1], v[2], v[3]}; }

bool finite_transform(const transform& mapping) {
    return std::ranges::all_of(mapping.x, finite) && std::ranges::all_of(mapping.y, finite);
}

} // namespace

bool scope::read(const khaoz_canvas_row& row, uint32_t index) {
    if (row.kind >= KHAOZ_CANVAS_CLIP_BEGIN && row.kind <= KHAOZ_CANVAS_TRANSFORM_END && row.flags != 0)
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
    current_.clip_index = static_cast<uint32_t>(clips_.size());
    current_.bounds = extent;
}

void scope::push_clip(const khaoz_canvas_row& row, uint32_t index) {
    push({.kind = row.kind, .row = index});
    instance item{};
    static_cast<void>(make_primitive(row, index, item));
    store_clip({.bounds = item.bounds, .radii = item.radii});
}

void scope::open_layer(const layer_control& control) {
    const auto inverse = control.mapping.inverse();
    if (!inverse)
        throw input_failure{KHAOZ_CANVAS_REASON_TRANSFORM, control.row};
    push({.kind = KHAOZ_CANVAS_LAYER_BEGIN, .row = control.row});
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
    const transform mapping{read_vector(row.extra), read_vector(row.extra + 4)};
    if (!finite_transform(mapping))
        throw input_failure{KHAOZ_CANVAS_REASON_NONFINITE, index};
    const auto combined = mapping.then(current_.mapping);
    const auto inverse = combined.inverse();
    if (!finite_transform(combined) || !inverse)
        throw input_failure{KHAOZ_CANVAS_REASON_TRANSFORM, index};
    push({.kind = row.kind, .row = index});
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
    constexpr uint32_t snap = KHAOZ_CANVAS_SNAP;
    if ((primitive.meta[1] & snap) != 0) {
        const auto original = primitive.bounds;
        primitive.bounds = snap_bounds(placement.mapping, original);
        if (primitive.meta[0] == KHAOZ_CANVAS_BOX) {
            const auto pixel = device_inset(placement.inverse, 1);
            if (original[2] - original[0] == 1)
                primitive.bounds[2] = primitive.bounds[0] + pixel[0];
            if (original[3] - original[1] == 1)
                primitive.bounds[3] = primitive.bounds[1] + pixel[1];
            const auto inset = device_inset(placement.inverse, primitive.parameters[0]);
            primitive.parameters[0] = inset[0];
            primitive.parameters[1] = inset[1];
        }
        primitive.geometry = primitive.bounds;
    }
    primitive.geometry = placement.mapping.enclosing(primitive.geometry);
    primitive.scope_meta[0] = placement.clip_index;
    if (placement.clip_index != 0) {
        const auto clipped = intersect({placement.bounds, primitive.geometry});
        if (placement.clip_is_rect && clipped == primitive.geometry)
            primitive.scope_meta[0] = 0;
        primitive.geometry = clipped;
    }
    primitive.mapping = placement.mapping;
    primitive.inverse = placement.inverse;
}

} // namespace khaoz::render::canvas
