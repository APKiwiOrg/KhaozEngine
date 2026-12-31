#pragma once

#include "render/canvas/canvas_plan.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstdint>
#include <string_view>
#include <vector>

namespace khaoz::test::canvas {

using namespace render::canvas;

// Rows and tables of one call into the canvas.
struct page {
    std::vector<khaoz_canvas_row> rows;
    std::vector<khaoz_canvas_text> texts;
    std::vector<uint16_t> units;
    std::vector<khaoz_canvas_picture> pictures;

    khaoz_canvas_row& add(uint32_t kind) {
        khaoz_canvas_row row{};
        row.kind = kind;
        return rows.emplace_back(row);
    }

    khaoz_canvas_row& write(khaoz_text_font_token font, std::u16string_view line, point place,
                            const khaoz_text_style& style) {
        const auto start = static_cast<uint32_t>(units.size());
        units.insert(units.end(), line.begin(), line.end());
        texts.push_back({font, style, start, static_cast<uint32_t>(line.size())});
        auto& row = add(KHAOZ_CANVAS_TEXT);
        row.data = static_cast<uint32_t>(texts.size());
        row.bounds[0] = place[0];
        row.bounds[1] = place[1];
        row.color[3] = 1;
        return row;
    }

    khaoz_canvas_row& open_scale(float scale, point move = {}) {
        auto& row = add(KHAOZ_CANVAS_TRANSFORM_BEGIN);
        row.extra[0] = row.extra[5] = scale;
        row.extra[2] = move[0];
        row.extra[6] = move[1];
        return row;
    }

    [[nodiscard]] display_list list() const {
        return {.rows = rows, .pictures = pictures, .output = {2000, 400}, .text = {texts, units}};
    }
};

inline khaoz_canvas_reason refused(plan& display, const page& input, uint32_t row) {
    try {
        display.read(input.list());
    } catch (const input_failure& failure) {
        CHECK(failure.row == row);
        return failure.reason;
    }
    return KHAOZ_CANVAS_REASON_NONE;
}

} // namespace khaoz::test::canvas
