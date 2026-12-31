#pragma once

#include "pen.hpp"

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
    // The style flags that measure and draw it.
    uint32_t flags;
};

// Finds the lines of a text one after the other, by the rules of TextLayout.Wrap. The unit at which a line starts
// says everything that it needs from the lines before it.
class line_breaker {
  public:
    line_breaker(const font& face, const khaoz_text_break_desc& desc);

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
    [[nodiscard]] size_t place_fitting(pen& line, size_t start) const;
    [[nodiscard]] text_line shorten(const text_line& line, size_t limit) const;

    const font* face_;
    khaoz_text_style style_;
    std::span<const uint16_t> text_;
    float max_width_;
    uint32_t options_;
};

} // namespace khaoz::render::text
