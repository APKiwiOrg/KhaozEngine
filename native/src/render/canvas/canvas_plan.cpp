#include "canvas_plan.hpp"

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

image_key image_for(const display_list& display, const khaoz_canvas_row& row, uint32_t index, table_rows first_uses) {
    uint32_t picture = 0;
    bool repeat = false;
    if (row.kind == KHAOZ_CANVAS_PICTURE || row.kind == KHAOZ_CANVAS_FRAME) {
        if (row.data == 0)
            throw input_failure{KHAOZ_CANVAS_REASON_TABLE, index};
        picture = row.data;
    } else if (row.kind == KHAOZ_CANVAS_TRIANGLES) {
        picture = row.data;
    } else if (row.fill != 0) {
        const auto& fill = entry(display.fills, {.index = row.fill, .row = index});
        auto& first = first_uses.fills[row.fill - 1];
        if (first == KHAOZ_CANVAS_NO_ROW) {
            require_fill(fill, index);
            first = index;
        }
        picture = fill.picture;
        repeat = picture != 0;
    }
    if (picture == 0)
        return {};
    const auto& binding = entry(display.pictures, {.index = picture, .row = index});
    auto& first = first_uses.pictures[picture - 1];
    if (first == KHAOZ_CANVAS_NO_ROW)
        first = index;
    if (binding.sampler != KHAOZ_CANVAS_POINT && binding.sampler != KHAOZ_CANVAS_LINEAR)
        throw input_failure{KHAOZ_CANVAS_REASON_SAMPLER, index};
    return {binding.texture, binding.sampler, repeat};
}

uint32_t allowed_flags(const khaoz_canvas_row& row, uint32_t index) {
    constexpr uint32_t additive = KHAOZ_CANVAS_ADDITIVE;
    constexpr uint32_t snap = KHAOZ_CANVAS_SNAP;
    constexpr uint32_t repeat_edges = KHAOZ_CANVAS_REPEAT_EDGES;
    constexpr uint32_t repeat_center = KHAOZ_CANVAS_REPEAT_CENTER;
    constexpr uint32_t inside = KHAOZ_CANVAS_SHADOW_INSIDE;
    constexpr uint32_t knockout = KHAOZ_CANVAS_SHADOW_KNOCKOUT;
    switch (row.kind) {
    case KHAOZ_CANVAS_BOX:
    case KHAOZ_CANVAS_PICTURE:
        return additive | snap;
    case KHAOZ_CANVAS_FRAME:
        return additive | snap | repeat_edges | repeat_center;
    case KHAOZ_CANVAS_SHADOW:
        return additive | inside | knockout;
    case KHAOZ_CANVAS_ARC:
    case KHAOZ_CANVAS_TRIANGLES:
        return additive;
    default:
        throw input_failure{KHAOZ_CANVAS_REASON_KIND, index};
    }
}

} // namespace

void plan::read(const display_list& display) {
    const khaoz::fp::FpScope fp;
    instances_.clear();
    runs_.clear();
    clips_.clear();
    scope transforms(clips_);
    instances_.reserve(display.rows.size());
    picture_rows_.assign(display.pictures.size(), KHAOZ_CANVAS_NO_ROW);
    fill_rows_.assign(display.fills.size(), KHAOZ_CANVAS_NO_ROW);

    for (uint32_t index = 0; index < display.rows.size(); ++index) {
        const auto& row = display.rows[index];
        if (transforms.read(row, index))
            continue;
        if ((row.flags & ~allowed_flags(row, index)) != 0)
            throw input_failure{KHAOZ_CANVAS_REASON_FLAGS, index};
        const auto image = image_for(display, row, index, {.pictures = picture_rows_, .fills = fill_rows_});
        instance primitive{};
        if (make_primitive(row, index, primitive)) {
            transforms.place(primitive);
            if (has_area(primitive.geometry))
                append(primitive, image, index);
        }
    }
    transforms.finish();

    for (size_t index = 0; index < display.fills.size(); ++index)
        if (fill_rows_[index] == KHAOZ_CANVAS_NO_ROW) {
            const auto& fill = display.fills[index];
            require_fill(fill, KHAOZ_CANVAS_NO_ROW);
            if (fill.picture > display.pictures.size())
                throw input_failure{KHAOZ_CANVAS_REASON_TABLE};
        }
}

void plan::append(instance item, image_key image, uint32_t source_row) {
    const auto first = static_cast<uint32_t>(instances_.size());
    if (runs_.empty() || (image.texture && runs_.back().image.texture && image != runs_.back().image))
        runs_.push_back({image, first, 0, source_row});
    auto& batch = runs_.back();
    if (!batch.image.texture && image.texture) {
        batch.image = image;
        batch.first_image_row = source_row;
    }
    ++batch.count;
    instances_.push_back(item);
}

} // namespace khaoz::render::canvas
