#include "canvas_plan.hpp"
#include "canvas_layers.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>

namespace khaoz::render::canvas {
namespace {

struct table_entry {
    uint32_t index;
    uint32_t row;
};

struct table_rows {
    std::span<uint32_t> pictures;
    std::span<uint32_t> fills;
};

template <class T> const T& entry(std::span<const T> entries, table_entry requested) {
    if (requested.index == 0 || requested.index > entries.size())
        throw input_failure{KHAOZ_CANVAS_REASON_TABLE, requested.row};
    return entries[requested.index - 1];
}

uint32_t fill_picture(const display_list& display, uint32_t number, uint32_t index, table_rows first_uses) {
    if (number == 0)
        return 0;
    const auto& fill = entry(display.fills, {.index = number, .row = index});
    if (fill.kind == KHAOZ_CANVAS_FILL_PICTURE_MIX)
        throw input_failure{KHAOZ_CANVAS_REASON_FILL, index};
    auto& first = first_uses.fills[number - 1];
    if (first == KHAOZ_CANVAS_NO_ROW) {
        require_fill(fill, index);
        first = index;
    }
    return fill.picture;
}

image_key image_for(const display_list& display, const khaoz_canvas_row& row, uint32_t index, table_rows first_uses) {
    uint32_t picture = 0;
    bool repeat = false;
    if (row.kind == KHAOZ_CANVAS_PICTURE || row.kind == KHAOZ_CANVAS_FRAME) {
        if (row.data == 0)
            throw input_failure{KHAOZ_CANVAS_REASON_TABLE, index};
        picture = row.data;
        if ((row.flags & KHAOZ_CANVAS_PICTURE_PAINT) != 0 && row.fill != 0) {
            const auto& mix = entry(display.fills, {.index = row.fill, .row = index});
            if (mix.kind != KHAOZ_CANVAS_FILL_PICTURE_MIX)
                throw input_failure{KHAOZ_CANVAS_REASON_FILL, index};
            auto& first = first_uses.fills[row.fill - 1];
            if (first == KHAOZ_CANVAS_NO_ROW) {
                require_fill(mix, index);
                first = index;
            }
        }
    } else if (row.kind == KHAOZ_CANVAS_TRIANGLES) {
        picture = row.data;
    } else {
        picture = fill_picture(display, row.fill, index, first_uses);
        if ((row.flags & KHAOZ_CANVAS_BOX_MIX) != 0) {
            const uint32_t second = fill_picture(display, row.data, index, first_uses);
            if (picture != 0 && second != 0 && picture != second)
                throw input_failure{KHAOZ_CANVAS_REASON_FILL, index};
            if (picture == 0)
                picture = second;
        }
        repeat = picture != 0;
    }
    if (picture == 0)
        return {};
    const auto& binding = entry(display.pictures, {.index = picture, .row = index});
    auto& first = first_uses.pictures[picture - 1];
    if (first == KHAOZ_CANVAS_NO_ROW)
        first = index;
    require_sampler(binding, index);
    return {binding.texture, binding.sampler, repeat};
}

uint32_t allowed_flags(const khaoz_canvas_row& row, uint32_t index) {
    constexpr uint32_t additive = KHAOZ_CANVAS_ADDITIVE;
    constexpr uint32_t snap = KHAOZ_CANVAS_SNAP;
    constexpr uint32_t repeat_edges = KHAOZ_CANVAS_REPEAT_EDGES;
    constexpr uint32_t repeat_center = KHAOZ_CANVAS_REPEAT_CENTER;
    constexpr uint32_t inside = KHAOZ_CANVAS_SHADOW_INSIDE;
    constexpr uint32_t knockout = KHAOZ_CANVAS_SHADOW_KNOCKOUT;
    constexpr uint32_t picture_paint = KHAOZ_CANVAS_PICTURE_PAINT | KHAOZ_CANVAS_PICTURE_PREMULTIPLIED;
    switch (row.kind) {
    case KHAOZ_CANVAS_BOX:
        return additive | snap | KHAOZ_CANVAS_BOX_MIX;
    case KHAOZ_CANVAS_PICTURE:
        return additive | snap | picture_paint;
    case KHAOZ_CANVAS_FRAME:
        return additive | snap | repeat_edges | repeat_center | picture_paint;
    case KHAOZ_CANVAS_SHADOW:
        return additive | snap | inside | knockout;
    case KHAOZ_CANVAS_ARC:
    case KHAOZ_CANVAS_TRIANGLES:
        return additive;
    default:
        throw input_failure{KHAOZ_CANVAS_REASON_KIND, index};
    }
}

} // namespace

void plan::read(const display_list& display, quad_mode mode) {
    const khaoz::fp::FpScope fp;
    passes_.begin(display.output);
    clips_.clear();
    clip_interiors_.clear();
    scope transforms(clips_, clip_interiors_);
    picture_rows_.assign(display.pictures.size(), KHAOZ_CANVAS_NO_ROW);
    fill_rows_.assign(display.fills.size(), KHAOZ_CANVAS_NO_ROW);
    layers windows(passes_, transforms, display.pictures, picture_rows_, display.pixel_limit);
    texts_.begin(display.text);

    for (uint32_t index = 0; index < display.rows.size(); ++index) {
        const auto& row = display.rows[index];
        if (windows.read(row, index) || transforms.read(row, index))
            continue;
        if (row.kind == KHAOZ_CANVAS_TEXT) {
            texts_.read(row, index,
                        {passes_, transforms, windows.target(), windows.invisible() || transforms.hidden()});
            continue;
        }
        if ((row.flags & ~allowed_flags(row, index)) != 0)
            throw input_failure{KHAOZ_CANVAS_REASON_FLAGS, index};
        const auto image = image_for(display, row, index, {.pictures = picture_rows_, .fills = fill_rows_});
        instance primitive{};
        if (make_primitive(row, index, primitive) && !windows.invisible() && !transforms.hidden()) {
            transforms.place(primitive);
            if (has_area(primitive.geometry))
                passes_.append(windows.target(), primitive, image, index);
        }
    }
    transforms.finish();
    texts_.finish();
    passes_.finish(mode, {.clip_interiors = clip_interiors_, .fills = display.fills, .extents = display.extents});

    for (size_t index = 0; index < display.fills.size(); ++index)
        if (fill_rows_[index] == KHAOZ_CANVAS_NO_ROW) {
            const auto& fill = display.fills[index];
            require_fill(fill, KHAOZ_CANVAS_NO_ROW);
            if (fill.picture > display.pictures.size())
                throw input_failure{KHAOZ_CANVAS_REASON_TABLE};
        }
}

} // namespace khaoz::render::canvas
