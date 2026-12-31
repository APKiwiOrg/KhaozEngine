#include "canvas_layers.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::render::canvas {
namespace {

vector source_bounds(const khaoz_canvas_row& row) {
    return {row.bounds[0], row.bounds[1], row.bounds[0] + row.bounds[2], row.bounds[1] + row.bounds[3]};
}

transform layer_motion(const khaoz_canvas_row& row) {
    return {{row.extra[0], row.extra[1], row.extra[2], 0}, {row.extra[4], row.extra[5], row.extra[6], 0}};
}

// How a layer that is drawn at rest moves on the device.
struct device_motion {
    // From the pixels at rest to the units of the parent, where the transform of the layer has moved them.
    transform from_pixels;
    // From the pixels that show to the ones at rest.
    transform back;
};

// Nothing when the layer leaves no area.
std::optional<device_motion> motion_on_device(const transform& motion, const transform& parent) {
    const auto units = parent.inverse();
    if (!units)
        return std::nullopt;
    const auto from_pixels = units->then(motion);
    const auto back = from_pixels.then(parent).inverse();
    return back ? std::optional{device_motion{from_pixels, *back}} : std::nullopt;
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
    require_sampler(picture, source_row);
    auto& first = picture_rows_[mask - 1];
    if (first == KHAOZ_CANVAS_NO_ROW)
        first = source_row;
    return {.mask = picture.texture, .mask_sampler = picture.sampler};
}

void layers::open(const khaoz_canvas_row& row, uint32_t index) {
    if (depth_ == stack_.size())
        throw input_failure{KHAOZ_CANVAS_REASON_NESTING, index};
    if ((row.flags & ~uint32_t{KHAOZ_CANVAS_AT_REST}) != 0)
        throw input_failure{KHAOZ_CANVAS_REASON_FLAGS, index};
    require_coordinates(row.bounds, index);
    require_coordinates(row.extra, index);
    require_coordinates(std::span{row.parameters, 1}, index);
    if (row.bounds[2] < 0 || row.bounds[3] < 0)
        throw input_failure{KHAOZ_CANVAS_REASON_NEGATIVE_SIZE, index};
    const float opacity = row.parameters[0];
    if (opacity < 0 || opacity > 1)
        throw input_failure{KHAOZ_CANVAS_REASON_OPACITY, index};
    const auto motion = layer_motion(row);
    // Without a scale or a turn there is nothing to filter, and each pixel of the picture stays exact.
    const bool at_rest = (row.flags & KHAOZ_CANVAS_AT_REST) != 0 && !translation_only(motion);
    const auto display = at_rest ? scopes_.mapping() : motion.then(scopes_.mapping());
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
             .device_pixels = false,
             .at_rest = at_rest};

    if (moved) {
        scopes_.open_layer(
            {.row = index, .mapping = display, .bounds = bounds, .isolated = false, .hidden = invisible_});
        invisible_ = scopes_.hidden();
        return;
    }

    auto available = scopes_.visible_extent(surface_extent(recording_.targets()[target_]));
    const auto on_device = at_rest ? motion_on_device(motion, display) : std::nullopt;
    if (on_device)
        available = on_device->back.enclosing(available);
    const bool shows = !invisible_ && !scopes_.hidden() && opacity > 0 && (!at_rest || on_device);
    const auto layout = shows ? crop_layer({.bounds = bounds, .available = available}, display, limit_) : std::nullopt;
    invisible_ = !layout;
    if (!invisible_) {
        target_ = recording_.add(layout->size);
        layer.crop = layout->crop;
        layer.device_pixels = layout->device_pixels;
        layer.image.layer = target_;
        layer.image.sampler = layout->device_pixels && !at_rest ? KHAOZ_CANVAS_POINT : KHAOZ_CANVAS_LINEAR;
        if (layout->device_pixels) {
            const auto first = display.apply({bounds[0], bounds[1]});
            const auto last = display.apply({bounds[2], bounds[3]});
            layer.mask_bounds = {first[0], first[1], last[0], last[1]};
            if (on_device)
                layer.motion = on_device->from_pixels;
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
    composite.meta[0] = layer_composite;
    composite.meta[3] = layer.image.mask != 0;
    if (layer.device_pixels && !layer.at_rest)
        scopes_.place_device(composite);
    else
        scopes_.place(composite, layer.motion, layer.row);
    if (has_area(composite.geometry)) {
        recording_.close(target);
        recording_.append(target_, composite, layer.image, index);
    }
}

} // namespace khaoz::render::canvas
