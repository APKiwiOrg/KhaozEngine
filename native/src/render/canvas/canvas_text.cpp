#include "canvas_text.hpp"

#include "render/text/font_refusal.hpp"
#include "render/text/font_registry.hpp"
#include "render/text/pen.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::render::canvas {
namespace {

// An em with less of a device pixel than this shows nothing.
constexpr float smallest_at_rest = 1.0F / 16;
// Many places are halfway between two, and a layer adds the same numbers in another order. A little below halfway
// already goes on, so that a window which starts to fade does not move its letters.
constexpr float tie = 1.0F / 256;

// The place of a letter in quarters of a device pixel.
struct pen_place {
    float whole;
    uint32_t quarter;
};

pen_place nearest_quarter(float x) {
    const float quarters = std::floor((x + tie) * 4 + 0.5F);
    const float whole = std::floor(quarters * 0.25F);
    return {whole, static_cast<uint32_t>(quarters - whole * 4)};
}

void check_style(const khaoz_text_style& style, uint32_t row) {
    require_coordinates(std::array{style.size, style.spacing, style.thicken}, row);
    if (style.size < 0)
        throw input_failure{KHAOZ_CANVAS_REASON_NEGATIVE_SIZE, row};
    if (style.thicken < 0 || style.thicken > KHAOZ_TEXT_MAX_THICKEN)
        throw input_failure{KHAOZ_CANVAS_REASON_RANGE, row};
    constexpr uint32_t known = uint32_t{KHAOZ_TEXT_NO_KERNING} | KHAOZ_TEXT_EQUAL_FIGURES | KHAOZ_TEXT_COLLAPSE_SPACES |
                               KHAOZ_TEXT_ELLIPSIS | KHAOZ_TEXT_NO_HEIGHT_FIT;
    if ((style.flags & ~known) != 0)
        throw input_failure{KHAOZ_CANVAS_REASON_FLAGS, row};
}

// Layout pixels: the width of the outline on each side, and the radius of the blur as in CSS.
struct text_edges {
    float outline;
    float soft;
};

text_edges edges_of(const khaoz_canvas_row& row) { return {row.parameters[0], row.parameters[1]}; }

void check_edges(const khaoz_canvas_row& row, uint32_t index) {
    require_coordinates(std::span{row.parameters, 2}, index);
    const auto [outline, soft] = edges_of(row);
    if (outline < 0 || soft < 0)
        throw input_failure{KHAOZ_CANVAS_REASON_RANGE, index};
}

} // namespace

void text_rows::begin(const text_tables& tables) {
    tables_ = tables;
    named_.assign(tables.texts.size(), 0);
    font_token_ = 0;
    font_.reset();
    letters_ = 0;
}

void text_rows::check(const source& from) {
    const auto& text = *from.text;
    check_style(text.style, from.row);
    if (text.start > tables_.units.size() || text.unit_count > tables_.units.size() - text.start)
        throw input_failure{KHAOZ_CANVAS_REASON_TEXT, from.row};
    if (font_ && text.font == font_token_)
        return;
    try {
        font_ = text::fonts().get(text.font);
        font_token_ = text.font;
    } catch (const text::refused&) {
        throw input_failure{KHAOZ_CANVAS_REASON_FONT, from.row};
    }
}

void text_rows::read(const khaoz_canvas_row& row, uint32_t index, const text_target& target) {
    if ((row.flags & ~(uint32_t{KHAOZ_CANVAS_ADDITIVE} | KHAOZ_CANVAS_BASELINE)) != 0)
        throw input_failure{KHAOZ_CANVAS_REASON_FLAGS, index};
    require_coordinates(std::span{row.bounds, 2}, index);
    require_coordinates(row.color, index);
    check_edges(row, index);
    if (row.data == 0 || row.data > tables_.texts.size())
        throw input_failure{KHAOZ_CANVAS_REASON_TABLE, index};
    const source from{&tables_.texts[row.data - 1], index};
    check(from);
    named_[row.data - 1] = 1;
    if (target.hidden)
        return;
    try {
        append(row, from, target);
    } catch (const text::refused&) {
        throw input_failure{KHAOZ_CANVAS_REASON_FONT, index};
    }
}

void text_rows::append(const khaoz_canvas_row& row, const source& from, const text_target& target) {
    const auto& mapping = target.scopes.mapping();
    const auto& style = from.text->style;
    const float scale_x = mapping.x[0];
    const float scale_y = mapping.y[1];
    const float largest_scale = std::max(scale_x, scale_y);
    if (!axis_aligned(mapping) || scale_x <= 0 || scale_y <= 0 || style.size * largest_scale > KHAOZ_CANVAS_MAX_TEXT_EM)
        throw input_failure{KHAOZ_CANVAS_REASON_TRANSFORM, from.row};

    const auto [outline, soft] = edges_of(row);
    if (std::max(outline, soft) * largest_scale > KHAOZ_CANVAS_MAX_TEXT_EDGE)
        throw input_failure{KHAOZ_CANVAS_REASON_RANGE, from.row};
    if (style.size * std::min(scale_x, scale_y) < smallest_at_rest)
        return;

    const float units = font_->scale(style.size);
    // CSS blurs with half of the radius as the deviation.
    auto& letters = pages_.open({.font = from.text->font,
                                 .scale_x = units * scale_x,
                                 .scale_y = units * scale_y,
                                 .growth = font_->growth(style.size, style.thicken),
                                 .outline = outline / units,
                                 .blur = soft / 2 / units,
                                 .exact_heights = (style.flags & KHAOZ_TEXT_NO_HEIGHT_FIT) != 0},
                                font_);
    const float left = row.bounds[0] * scale_x + mapping.x[2];
    // Letters of several fonts stand on one line only when nothing is added to the place that they share.
    const float ascent = (row.flags & KHAOZ_CANVAS_BASELINE) != 0 ? 0 : font_->metrics(style.size).ascent;
    const float baseline = std::floor((row.bounds[1] + ascent) * scale_y + mapping.y[2] + tie + 0.5F);
    const auto& extent = target.recording.targets()[target.index].size;
    const auto clip =
        target.scopes.device_clip({0, 0, static_cast<float>(extent.width), static_cast<float>(extent.height)});

    instance item{};
    item.color = {row.color[0], row.color[1], row.color[2], row.color[3]};
    item.meta = {letter_kind, row.flags & KHAOZ_CANVAS_ADDITIVE, 0, 0};
    item.scope_meta[0] = clip.index;

    const auto draw = [&](const text::pen::letter& letter) {
        if (letter.shape.index == 0)
            return;
        const auto [whole, quarter] = nearest_quarter(left + letter.x * scale_x);
        const auto corners_of = [&](const text::letter_box& box) -> vector {
            return {whole + static_cast<float>(box.left), baseline + static_cast<float>(box.top),
                    whole + static_cast<float>(box.right), baseline + static_cast<float>(box.bottom)};
        };
        const auto* place = pages_.find(letters, letter.shape, quarter);
        if (!place) {
            if (!has_area(intersect({corners_of(letters.rough_box(letter.shape, quarter)), clip.bounds})))
                return;
            place = &pages_.add(letters, letter.shape, quarter);
        }
        const auto corners = corners_of(place->box);
        item.geometry = intersect({corners, clip.bounds});
        if (!has_area(item.geometry))
            return;
        if (++letters_ > KHAOZ_CANVAS_MAX_LETTERS)
            throw input_failure{KHAOZ_CANVAS_REASON_COUNT, from.row};
        item.bounds = corners;
        item.parameters = {static_cast<float>(place->x) - corners[0], static_cast<float>(place->y) - corners[1], 0, 0};
        target.recording.append(target.index, item, {.letters = place->page + 1}, from.row);
    };

    text::pen pen{*font_, style};
    const auto text = tables_.units.subspan(from.text->start, from.text->unit_count);
    for (size_t at = 0; at < text.size();) {
        const auto next = text::read_character(text, at);
        draw(pen.place(next.code));
        at += next.units;
    }
    if ((style.flags & KHAOZ_TEXT_ELLIPSIS) != 0)
        pen.place_ellipsis(draw);
}

void text_rows::finish() {
    for (size_t index = 0; index < named_.size(); ++index)
        if (named_[index] == 0)
            check({&tables_.texts[index], KHAOZ_CANVAS_NO_ROW});
}

} // namespace khaoz::render::canvas
