#pragma once

#include "piece_pen.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>

namespace khaoz::render::text {

struct text_line {
    static constexpr size_t no_next = SIZE_MAX;

    size_t start;
    size_t end;
    size_t next;
    float width;
    // An ellipsis stands behind it.
    bool shortened;
};

struct line_limits {
    float max_width;
    uint32_t align;
    uint32_t options;

    // The flags that a style needs so that a line is measured and drawn as it was broken.
    [[nodiscard]] uint32_t style_flags() const noexcept {
        return (options & KHAOZ_TEXT_BREAK_KEEP_SPACES) == 0 ? uint32_t{KHAOZ_TEXT_COLLAPSE_SPACES} : 0;
    }
    // Where a line of this width starts.
    [[nodiscard]] float indent(float width) const noexcept;
};

// Finds the lines of a text one after the other, by the rules of TextLayout.Wrap. The unit at which a line starts
// says everything that it needs from the lines before it.
class line_breaker {
  public:
    // The styles of the pieces hold the flags that the limits ask for.
    line_breaker(const pieced_text& text, const line_limits& limits) noexcept : text_(text), limits_(limits) {}

    // Nothing when the text holds no line from there on. An ellipsis marks what a last line leaves out.
    [[nodiscard]] std::optional<text_line> read(size_t from, bool last) const;

  private:
    [[nodiscard]] size_t skip_spaces(size_t at) const noexcept;
    [[nodiscard]] size_t break_units(size_t at) const noexcept;
    [[nodiscard]] bool in_word(size_t at) const noexcept;
    [[nodiscard]] size_t word_end(size_t at) const noexcept;
    [[nodiscard]] size_t paragraph_end(size_t at) const noexcept;
    [[nodiscard]] bool blank_from(size_t at) const noexcept;
    [[nodiscard]] std::optional<text_line> find(size_t from) const;
    [[nodiscard]] text_line fill(size_t start) const;
    [[nodiscard]] text_line unwrapped(size_t start) const;
    // Sets the letters of a word that fit, at least one, and returns the unit behind them.
    [[nodiscard]] size_t place_fitting(piece_pen& line, size_t start) const;
    [[nodiscard]] text_line shorten(const text_line& line, size_t limit) const;

    pieced_text text_;
    line_limits limits_;
};

} // namespace khaoz::render::text
