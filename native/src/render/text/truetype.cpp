#include "truetype.hpp"

#include "call_memory.hpp"
#include "font_refusal.hpp"

#include <utility>

#define STBTT_STATIC
#define STB_TRUETYPE_IMPLEMENTATION
#define STBTT_assert(condition) ((condition) ? (void)0 : ::khaoz::render::text::assertion_failed())
#define STBTT_malloc(bytes, memory) (static_cast<::khaoz::render::text::call_memory*>(memory)->allocate(bytes))
#define STBTT_free(data, memory) ((void)(data), (void)(memory))
#include <stb_truetype.h>

namespace khaoz::render::text {

struct truetype::reader {
    stbtt_fontinfo font{};
};

truetype::truetype(std::span<const uint8_t> file) {
    auto opened = std::make_unique<reader>();
    if (stbtt_InitFont(&opened->font, file.data(), 0) == 0)
        throw refused{KHAOZ_TEXT_REASON_FONT_TABLE, table_tag("cmap")};
    reader_ = std::move(opened);
}

truetype::~truetype() = default;

vertical_metrics truetype::vertical() const {
    vertical_metrics result{};
    stbtt_GetFontVMetrics(&reader_->font, &result.ascent, &result.descent, &result.line_gap);
    return result;
}

uint32_t truetype::find(char32_t code) const {
    const int found = stbtt_FindGlyphIndex(&reader_->font, static_cast<int>(code));
    return found > 0 && found < reader_->font.numGlyphs ? static_cast<uint32_t>(found) : 0;
}

int truetype::advance(uint32_t letter) const {
    int result = 0;
    stbtt_GetGlyphHMetrics(&reader_->font, static_cast<int>(letter), &result, nullptr);
    return result;
}

int truetype::kerning(uint32_t left, uint32_t right) const {
    return stbtt_GetGlyphKernAdvance(&reader_->font, static_cast<int>(left), static_cast<int>(right));
}

} // namespace khaoz::render::text
