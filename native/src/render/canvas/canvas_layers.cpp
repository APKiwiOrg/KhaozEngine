#include "canvas_layers.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::render::canvas {
namespace {

constexpr uint32_t composite_row = 0x100u;

vector source_bounds(const khaoz_canvas_row& row) {
    return {row.bounds[0], row.bounds[1], row.bounds[0] + row.bounds[2], row.bounds[1] + row.bounds[3]};
}

transform layer_motion(const khaoz_canvas_row& row) {
    return {{row.extra[0], row.extra[1], row.extra[2], 0}, {row.extra[4], row.extra[5], row.extra[6], 0}};
}

vector surface_extent(const pass& target) {
    return {0, 0, static_cast<float>(target.size.width), static_cast<float>(target.size.height)};
}

} // namespace

bool layers::read(const khaoz_canvas_row& row, uint32_t index) {
    if (row.kind == KHAOZ_CANVAS_LAYER_BEGIN) {
        open(row, index);
        return true;
    }
    if (row.kind == KHAOZ_CANVAS_LAYER_END) {
        close(index);
        return true;
    }
    return false;
}

image_key layers::mask_binding(mask_reference requested) const {
    const auto [mask, source_row] = requested;
    if (mask == 0)
        return {};
    if (mask > pictures_.size())
        throw input_failure{KHAOZ_CANVAS_REASON_TABLE, source_row};
    const auto& picture = pictures_[mask - 1];
    if (picture.sampler != KHAOZ_CANVAS_POINT && picture.sampler != KHAOZ_CANVAS_LINEAR)
        throw input_failure{KHAOZ_CANVAS_REASON_SAMPLER, source_row};
    auto& first = picture_rows_[mask - 1];
    if (first == KHAOZ_CANVAS_NO_ROW)
        first = source_row;
    return {.mask = picture.texture, .mask_sampler = picture.sampler};
}

void layers::open(const khaoz_canvas_row& row, uint32_t index) {
    if (depth_ == stack_.size())
        throw input_failure{KHAOZ_CANVAS_REASON_NESTING, index};
    if (row.flags != 0)
        throw input_failure{KHAOZ_CANVAS_REASON_FLAGS, index};
    if (!std::ranges::all_of(row.bounds, finite) || !std::ranges::all_of(row.extra, finite) ||
        !finite(row.parameters[0]))
        throw input_failure{KHAOZ_CANVAS_REASON_NONFINITE, index};
    if (row.bounds[2] < 0 || row.bounds[3] < 0)
        throw input_failure{KHAOZ_CANVAS_REASON_NEGATIVE_SIZE, index};
    const float opacity = row.parameters[0];
    if (opacity < 0 || opacity > 1)
        throw input_failure{KHAOZ_CANVAS_REASON_OPACITY, index};
    const auto motion = layer_motion(row);
    const auto display = motion.then(scopes_.mapping());
    const auto bounds = source_bounds(row);
    const auto image = mask_binding({.index = row.data, .row = index});
    const bool moved = opacity == 1 && row.data == 0 && translation_only(motion);
    auto& layer = stack_[depth_++];
    layer = {.mask_bounds = bounds,
             .crop = {},
             .motion = motion,
             .image = image,
             .opacity = opacity,
             .parent = target_,
             .row = index,
             .moved = moved,
             .parent_invisible = invisible_,
             .device_pixels = false};

    if (moved) {
        scopes_.open_layer(
            {.row = index, .mapping = display, .bounds = bounds, .isolated = false, .hidden = invisible_});
        invisible_ = scopes_.hidden();
        return;
    }

    const auto available = scopes_.visible_extent(surface_extent(recording_.targets()[target_]));
    const auto layout = !invisible_ && !scopes_.hidden() && opacity > 0
                            ? crop_layer({.bounds = bounds, .available = available}, display, limit_)
                            : std::nullopt;
    invisible_ = !layout;
    if (!invisible_) {
        target_ = recording_.add(layout->size);
        layer.crop = layout->crop;
        layer.device_pixels = layout->device_pixels;
        layer.image.layer = target_;
        layer.image.sampler = layout->device_pixels ? KHAOZ_CANVAS_POINT : KHAOZ_CANVAS_LINEAR;
        if (layout->device_pixels) {
            const auto first = display.apply({bounds[0], bounds[1]});
            const auto last = display.apply({bounds[2], bounds[3]});
            layer.mask_bounds = {first[0], first[1], last[0], last[1]};
        }
    }
    scopes_.open_layer({.row = index,
                        .mapping = layout ? layout->content : transform{},
                        .bounds = bounds,
                        .isolated = true,
                        .hidden = invisible_});
}

void layers::close(uint32_t index) {
    scopes_.close_layer(index);
    const auto& layer = stack_[--depth_];
    const auto target = target_;
    target_ = layer.parent;
    const bool emit = !layer.moved && !invisible_ && !recording_.targets()[target].empty();
    invisible_ = layer.parent_invisible;
    if (!emit)
        return;
    instance composite{};
    composite.bounds = layer.crop;
    composite.geometry = layer.crop;
    composite.extra[0] = layer.mask_bounds;
    const auto visible = recording_.targets()[target].size;
    const auto capacity = layer_capacity(visible, limit_);
    const auto inverse_width = 1.0F / static_cast<float>(capacity.width);
    const auto inverse_height = 1.0F / static_cast<float>(capacity.height);
    composite.parameters = {0, 0, static_cast<float>(visible.width) * inverse_width,
                            static_cast<float>(visible.height) * inverse_height};
    composite.extra[1] = {0.5F * inverse_width, 0.5F * inverse_height, 0, 0};
    composite.color = {1, 1, 1, layer.opacity};
    composite.meta[0] = composite_row;
    composite.meta[3] = layer.image.mask != 0;
    if (layer.device_pixels)
        scopes_.place_device(composite);
    else
        scopes_.place(composite, layer.motion, layer.row);
    if (has_area(composite.geometry)) {
        recording_.close(target);
        recording_.append(target_, composite, layer.image, index);
    }
}

} // namespace khaoz::render::canvas
