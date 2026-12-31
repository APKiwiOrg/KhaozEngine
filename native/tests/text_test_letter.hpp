#pragma once

#include "render/text/font.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <vector>

namespace khaoz::test::text {

// A letter on its own, a quarter of a pixel to the right.
struct drawn_letter {
    render::text::letter_box box;
    std::vector<uint8_t> pixels;

    [[nodiscard]] int rows() const { return -box.top; }
    // Zero outside, and otherwise the part of the pixel that is ink. Rows count from the top of the letter.
    [[nodiscard]] float ink(int row, int column) const {
        if (row < 0 || row >= box.height() || column < 0 || column >= box.width())
            return 0;
        const auto width = static_cast<size_t>(box.width());
        return static_cast<float>(pixels[static_cast<size_t>(row) * width + static_cast<size_t>(column)]) / 255;
    }
    [[nodiscard]] int column(float across) const { return static_cast<int>(across * static_cast<float>(box.width())); }
    [[nodiscard]] float darkest(int row) const {
        float result = 0;
        for (int x = 0; x < box.width(); ++x)
            result = std::max(result, ink(row, x));
        return result;
    }
};

inline drawn_letter draw(const render::text::font& face, char32_t code, const render::text::height_fit& heights,
                         float growth = 0) {
    const render::text::letter_shape shape{face.find(code).index, heights.scale(), heights, 0.25F, growth};
    drawn_letter result{face.outlines().box(shape), {}};
    result.pixels.resize(static_cast<size_t>(result.box.width()) * static_cast<size_t>(result.box.height()));
    face.outlines().draw(shape, result.box, result.pixels);
    return result;
}

} // namespace khaoz::test::text
