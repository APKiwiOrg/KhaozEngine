#pragma once

#include "height_fit.hpp"

#include <cstdint>
#include <memory>
#include <span>

namespace khaoz::render::text {

struct vertical_extent {
    int bottom;
    int top;
};

struct vertical_metrics {
    int em;
    int ascent;
    int descent;
    int line_gap;
};

// A letter at one size. The scale across is pixels in one font unit, the shift is a part of a pixel to the right.
struct letter_shape {
    uint32_t index;
    float scale_x;
    height_fit heights;
    float shift;
    // How far every edge moves outwards, in font units.
    float growth{};
};

// Whole pixels from the pen on the baseline, downwards.
struct letter_box {
    int left;
    int top;
    int right;
    int bottom;

    [[nodiscard]] int width() const noexcept { return right - left; }
    [[nodiscard]] int height() const noexcept { return bottom - top; }
};

// Other numbers are font units. The file outlives this object and has passed check_tables.
class truetype {
  public:
    explicit truetype(std::span<const uint8_t> file);
    ~truetype();
    truetype(const truetype&) = delete;
    truetype& operator=(const truetype&) = delete;

    [[nodiscard]] vertical_metrics vertical() const;
    // Zero when the font has no letter for the character.
    [[nodiscard]] uint32_t find(char32_t code) const;
    [[nodiscard]] int advance(uint32_t letter) const;
    [[nodiscard]] int kerning(uint32_t left, uint32_t right) const;
    // Zero for index zero and for a letter without an outline.
    [[nodiscard]] vertical_extent vertical_box(uint32_t letter) const;
    [[nodiscard]] letter_box unit_box(uint32_t letter) const;
    // Covers the letter however its heights are fitted. It takes a fraction of the time of the exact box.
    [[nodiscard]] letter_box rough_box(const letter_shape& letter) const;
    [[nodiscard]] letter_box box(const letter_shape& letter) const;
    // One byte a pixel, the part of it that the outline covers.
    void draw(const letter_shape& letter, const letter_box& box, std::span<uint8_t> pixels) const;

  private:
    struct reader;
    std::unique_ptr<const reader> reader_;
};

} // namespace khaoz::render::text
