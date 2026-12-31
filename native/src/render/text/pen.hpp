#pragma once

#include "font.hpp"

#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render::text {

struct character {
    char32_t code;
    size_t units;
};

// A surrogate pair is one character. A surrogate without its partner is one that no font has.
[[nodiscard]] character read_character(std::span<const uint16_t> text, size_t at);

// Sets the letters of one line from left to right. Measuring, breaking and drawing all use it, so they agree.
class pen {
  public:
    struct letter {
        glyph shape;
        float x;
    };

    pen(const font& face, const khaoz_text_style& style);

    // An empty shape for a character that takes no room.
    letter place(char32_t code);
    void place(std::span<const uint16_t> text);
    void place_ellipsis();
    // Sums in reading order and single precision, as SpriteFont does, so a line breaks at the same word.
    [[nodiscard]] float width() const noexcept { return x_; }

  private:
    const font* face_;
    float scale_;
    float spacing_;
    bool kerning_;
    bool equal_figures_;
    bool collapse_spaces_;
    bool after_space_{};
    glyph last_{};
    float x_{};
};

[[nodiscard]] float measure(const font& face, const khaoz_text_style& style, std::span<const uint16_t> text);

} // namespace khaoz::render::text
