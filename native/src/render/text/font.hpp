#pragma once

#include "truetype.hpp"

#include "khaoz/khaoz_text.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render::text {

// A letter of the font. Index zero stands for nothing to draw.
struct glyph {
    static constexpr uint8_t ascii_count = 95;

    uint16_t index{};
    int16_t advance{};
    // Its place among the printable ASCII characters, or ascii_count.
    uint8_t ascii{ascii_count};
    bool figure{};
};

// Never changes after its construction, so any thread may read it.
class font {
  public:
    explicit font(std::span<const uint8_t> file);

    // The letter that stands for a character: its own, the one of a question mark, or none for a control character.
    [[nodiscard]] glyph find(char32_t code) const { return code < latin_.size() ? latin_[code] : read(code); }
    [[nodiscard]] bool has(char32_t code) const { return file_.find(code) != 0; }
    [[nodiscard]] int kerning(glyph left, glyph right) const;
    // The advance of the widest figure.
    [[nodiscard]] int figure_advance() const noexcept { return figure_advance_; }
    // Pixels in one font unit.
    [[nodiscard]] float scale(float size) const noexcept;
    // How far the edges of a thicker letter move outwards, in font units. The size is not zero.
    [[nodiscard]] float growth(float size, float thicken) const noexcept;
    [[nodiscard]] khaoz_text_metrics metrics(float size) const noexcept;
    // How high the capitals are in pixels, or half of the ascent without a capital.
    [[nodiscard]] float capital_height(float size) const noexcept;
    [[nodiscard]] const truetype& outlines() const noexcept { return file_; }
    // Empty for a font without small letters, such as one of icons.
    [[nodiscard]] const letter_lines& lines() const noexcept { return lines_; }

  private:
    [[nodiscard]] glyph read(char32_t code) const;

    std::vector<uint8_t> bytes_;
    truetype file_;
    vertical_metrics vertical_;
    glyph missing_;
    std::array<glyph, 0x180> latin_;
    // Searching the pair lookup of a font takes ten times as long as the rest of measuring a letter.
    std::array<int16_t, size_t{glyph::ascii_count} * glyph::ascii_count> ascii_pairs_;
    int figure_advance_{};
    int capital_height_{};
    letter_lines lines_;
};

} // namespace khaoz::render::text
