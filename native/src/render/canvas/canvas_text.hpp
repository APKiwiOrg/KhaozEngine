#pragma once

#include "canvas_passes.hpp"
#include "canvas_scope.hpp"
#include "render/text/letter_pages.hpp"

#include <memory>
#include <span>
#include <vector>

namespace khaoz::render::canvas {

inline constexpr uint32_t letter_kind = KHAOZ_CANVAS_TEXT;

struct text_tables {
    std::span<const khaoz_canvas_text> texts;
    std::span<const uint16_t> units;
};

struct text_target {
    passes& recording;
    const scope& scopes;
    uint32_t index;
    bool hidden;
};

// Turns a text row into one instance for each letter that shows.
class text_rows {
  public:
    explicit text_rows(uint32_t limit = KHAOZ_CANVAS_MAX_LETTERS) noexcept : limit_(limit) {}
    void begin(const text_tables& tables);
    void read(const khaoz_canvas_row& row, uint32_t index, const text_target& target);
    // Checks the entries of the table that no row named.
    void finish();

    [[nodiscard]] text::letter_pages& pages() noexcept { return pages_; }

  private:
    struct source {
        const khaoz_canvas_text* text;
        uint32_t row;
    };

    void check(const source& from);
    void append(const khaoz_canvas_row& row, const source& from, const text_target& target);

    text_tables tables_;
    std::vector<uint8_t> named_;
    khaoz_text_font_token font_token_{};
    std::shared_ptr<const text::font> font_;
    text::letter_pages pages_;
    const uint32_t limit_;
    uint32_t letters_{};
};

} // namespace khaoz::render::canvas
