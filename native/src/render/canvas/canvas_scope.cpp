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

void scope::push_clip(const khaoz_canvas_row& row, uint32_t index) {
    const auto previous = current_.clip_index;
    push({.kind = row.kind, .row = index});
    instance item{};
    const bool drawable = make_primitive(row, index, item);
    auto bounds = drawable ? current_.mapping.enclosing(item.bounds) : vector{};
    if (previous != 0)
        bounds = intersect({current_.bounds, bounds});
    clips_.push_back({item.bounds, item.radii, current_.inverse, {previous, 0, 0, 0}});
    current_.clip_index = static_cast<uint32_t>(clips_.size());
    current_.bounds = bounds;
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

void scope::place(instance& primitive) const {
    constexpr uint32_t snap = KHAOZ_CANVAS_SNAP;
    if ((primitive.meta[1] & snap) != 0) {
        const auto original = primitive.bounds;
        primitive.bounds = snap_bounds(current_.mapping, original);
        if (primitive.meta[0] == KHAOZ_CANVAS_BOX) {
            const auto pixel = device_inset(current_.inverse, 1);
            if (original[2] - original[0] == 1)
                primitive.bounds[2] = primitive.bounds[0] + pixel[0];
            if (original[3] - original[1] == 1)
                primitive.bounds[3] = primitive.bounds[1] + pixel[1];
            const auto inset = device_inset(current_.inverse, primitive.parameters[0]);
            primitive.parameters[0] = inset[0];
            primitive.parameters[1] = inset[1];
        }
        primitive.geometry = primitive.bounds;
    }
    primitive.geometry = current_.mapping.enclosing(primitive.geometry);
    if (current_.clip_index != 0)
        primitive.geometry = intersect({current_.bounds, primitive.geometry});
    primitive.mapping = current_.mapping;
    primitive.inverse = current_.inverse;
    primitive.scope_meta[0] = current_.clip_index;
}

} // namespace khaoz::render::canvas
