#include "truetype.hpp"

#include "call_memory.hpp"
#include "font_refusal.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <utility>
#include <vector>

#define STBTT_STATIC
#define STB_TRUETYPE_IMPLEMENTATION
#define STBTT_assert(condition) ((condition) ? (void)0 : ::khaoz::render::text::assertion_failed())
#define STBTT_malloc(bytes, memory) (static_cast<::khaoz::render::text::call_memory*>(memory)->allocate(bytes))
#define STBTT_free(data, memory) ((void)(data), (void)(memory))
#include <stb_truetype.h>

namespace khaoz::render::text {
namespace {

// The heights at which the outline turns between up and down, or runs flat. A control point beyond both ends of its
// curve stands for the peak between them.
std::vector<int> ends_of(std::span<const stbtt_vertex> outline) {
    std::vector<int> result;
    std::vector<int> contour;
    const auto close = [&] {
        for (size_t at = 0; at < contour.size(); ++at) {
            const int before = contour[(at + contour.size() - 1) % contour.size()];
            const int after = contour[(at + 1) % contour.size()];
            const int here = contour[at];
            if ((here >= before && here >= after) || (here <= before && here <= after))
                result.push_back(here);
        }
        contour.clear();
    };
    int from = 0;
    for (const stbtt_vertex& point : outline) {
        // The last point of a contour is its first one again.
        if (point.type == STBTT_vmove) {
            close();
        } else {
            const auto [low, high] = std::minmax({from, int{point.y}});
            if (point.type == STBTT_vcurve && (point.cy < low || point.cy > high))
                contour.push_back(point.cy);
            contour.push_back(point.y);
        }
        from = point.y;
    }
    close();
    return result;
}

// Moves the heights of an outline, which stay in font units.
void fit(std::span<stbtt_vertex> outline, const height_map& heights, float scale) {
    const auto fitted = [&](stbtt_vertex_type height) {
        constexpr float most = std::numeric_limits<stbtt_vertex_type>::max();
        return static_cast<stbtt_vertex_type>(std::clamp(std::round(heights.pixels(height) / scale), -most, most));
    };
    for (stbtt_vertex& point : outline) {
        point.y = fitted(point.y);
        point.cy = fitted(point.cy);
    }
}

} // namespace

struct truetype::reader {
    stbtt_fontinfo font{};

    [[nodiscard]] std::span<stbtt_vertex> outline(uint32_t letter, call_memory& memory) const;
    [[nodiscard]] letter_box box(const letter_shape& letter, const height_map& heights) const;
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

vertical_extent truetype::vertical_box(uint32_t letter) const {
    vertical_extent result{};
    if (letter != 0)
        stbtt_GetGlyphBox(&reader_->font, static_cast<int>(letter), nullptr, &result.bottom, nullptr, &result.top);
    return result;
}

std::span<stbtt_vertex> truetype::reader::outline(uint32_t letter, call_memory& memory) const {
    stbtt_fontinfo opened = font;
    opened.userdata = &memory;
    stbtt_vertex* points = nullptr;
    const int count = stbtt_GetGlyphShape(&opened, static_cast<int>(letter), &points);
    return {points, static_cast<size_t>(std::max(count, 0))};
}

letter_box truetype::reader::box(const letter_shape& letter, const height_map& heights) const {
    int left = 0;
    int bottom = 0;
    int right = 0;
    int top = 0;
    if (stbtt_GetGlyphBox(&font, static_cast<int>(letter.index), &left, &bottom, &right, &top) == 0)
        return {};
    const auto across = [&](int units) { return static_cast<float>(units) * letter.scale_x + letter.shift; };
    letter_box result{static_cast<int>(std::floor(across(left))), -static_cast<int>(std::ceil(heights.pixels(top))),
                      static_cast<int>(std::ceil(across(right))),
                      -static_cast<int>(std::floor(heights.pixels(bottom)))};
    result.right = std::max(result.right, result.left + 1);
    result.bottom = std::max(result.bottom, result.top + 1);
    return result;
}

letter_box truetype::rough_box(const letter_shape& letter) const {
    letter_box result = reader_->box(letter, height_map{letter.heights.scale()});
    if (letter.heights.active() && result.height() != 0) {
        result.top -= 2;
        ++result.bottom;
    }
    return result;
}

letter_box truetype::box(const letter_shape& letter) const {
    height_map heights{letter.heights.scale()};
    if (letter.heights.active()) {
        call_memory memory;
        heights = letter.heights.map(ends_of(reader_->outline(letter.index, memory)));
    }
    return reader_->box(letter, heights);
}

void truetype::draw(const letter_shape& letter, const letter_box& box, std::span<uint8_t> pixels) const {
    // With the 0.35 pixels that stb takes itself, a pixel of a small letter is wrong by up to a third.
    constexpr float curve_error = 0.01F;
    call_memory memory;
    const auto outline = reader_->outline(letter.index, memory);
    const float scale_y = letter.heights.scale();
    if (letter.heights.active())
        fit(outline, letter.heights.map(ends_of(outline)), scale_y);
    // stb takes one error for both directions and measures it at the smaller scale.
    const auto [smaller, larger] = std::minmax(letter.scale_x, scale_y);
    stbtt__bitmap output{box.width(), box.height(), box.width(), pixels.data()};
    stbtt_Rasterize(&output, curve_error * smaller / larger, outline.data(), static_cast<int>(outline.size()),
                    letter.scale_x, scale_y, letter.shift, 0, box.left, box.top, 1, &memory);
}

} // namespace khaoz::render::text
