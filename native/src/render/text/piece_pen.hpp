#pragma once

#include "pen.hpp"

#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render::text {

// A part of a text with a look of its own, or a gap in the place of one unit.
struct text_piece {
    // None for a gap.
    const font* face;
    khaoz_text_style style;
    // The unit behind it.
    size_t end;
    float gap{};
};

// The pieces follow each other from the first unit of the text to its last one.
struct pieced_text {
    static constexpr size_t no_piece = SIZE_MAX;

    std::span<const uint16_t> units;
    std::span<const text_piece> pieces;

    [[nodiscard]] size_t piece_at(size_t unit) const noexcept;
    // This piece when it holds text, or the nearest one before it, or the nearest one behind it.
    [[nodiscard]] size_t text_beside(size_t piece) const noexcept;
};

// Sets the letters and the gaps of one line across the borders of its pieces. Two letters at a border do not kern, and
// the spacing of the left one stands between them.
class piece_pen {
  public:
    piece_pen(const pieced_text& text, size_t start);

    // Sets the next character or gap and returns the unit behind it.
    size_t place();
    void place_to(size_t end);
    // Takes the style of the text that it stands beside. Nothing happens in a text of gaps.
    void place_ellipsis();
    [[nodiscard]] float width() const noexcept { return run_start_ + pen_.width() + gap_; }

    // The part of the line that lies in the piece of the last character.
    [[nodiscard]] size_t piece() const noexcept { return piece_; }
    [[nodiscard]] float run_start() const noexcept { return run_start_; }
    [[nodiscard]] float run_width() const noexcept { return pen_.width() + gap_; }

  private:
    void enter(size_t piece);

    const pieced_text* text_;
    size_t at_;
    size_t piece_;
    pen pen_;
    float run_start_{};
    float gap_{};
};

} // namespace khaoz::render::text
