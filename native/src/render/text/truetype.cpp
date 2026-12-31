#include "truetype.hpp"

#include "call_memory.hpp"
#include "contour.hpp"
#include "font_refusal.hpp"

#include <algorithm>
#include <cmath>
#include <initializer_list>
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

// An outline whose numbers are parts of a font unit.
struct fine_outline {
    std::vector<stbtt_vertex> points;
    float parts;
};

contour_point middle(const contour_point& from, const contour_point& to) {
    return {(from.x + to.x) / 2, (from.y + to.y) / 2};
}

// Fits the heights of an outline and grows it. Its numbers are whole ones, so they get finer to be rounded only once.
fine_outline finish(std::span<const stbtt_vertex> outline, const height_map& heights, const letter_shape& letter) {
    fine_outline result{{}, 1};
    contour all;
    const auto fitted = [&](int x, int y) {
        return contour_point{static_cast<float>(x), heights.pixels(y) / letter.heights.scale()};
    };
    const auto add = [&](contour& points, uint8_t type, std::initializer_list<contour_point> more) {
        points.insert(points.end(), more);
        result.points.emplace_back().type = type;
    };
    for (auto first = outline.begin(); first != outline.end();) {
        const auto last =
            std::find_if(first + 1, outline.end(), [](const stbtt_vertex& point) { return point.type == STBTT_vmove; });
        contour points;
        contour_point from = fitted(first->x, first->y);
        add(points, STBTT_vmove, {});
        for (const stbtt_vertex& point : std::span{first + 1, last}) {
            const auto to = fitted(point.x, point.y);
            const auto control = fitted(point.cx, point.cy);
            if (point.type != STBTT_vcurve) {
                add(points, STBTT_vline, {to});
            } else if (letter.growth == 0) {
                add(points, STBTT_vcurve, {control, to});
            } else {
                // Only the control points move, and half a curve lies closer to them.
                const auto before = middle(from, control);
                const auto after = middle(control, to);
                add(points, STBTT_vcurve, {before, middle(before, after)});
                add(points, STBTT_vcurve, {after, to});
            }
            from = to;
        }
        if (letter.growth != 0)
            grow(points, letter.growth);
        // The last point of a contour is its first one again.
        all.push_back(points.empty() ? from : points.back());
        all.insert(all.end(), points.begin(), points.end());
        first = last;
    }

    constexpr float largest = std::numeric_limits<stbtt_vertex_type>::max();
    float farthest = 1;
    for (const contour_point& point : all)
        farthest = std::max({farthest, std::abs(point.x), std::abs(point.y)});
    result.parts = std::clamp(std::floor(largest / farthest), 1.0F, 16.0F);
    const auto whole = [&](float value) {
        return static_cast<stbtt_vertex_type>(std::clamp(std::round(value * result.parts), -largest, largest));
    };
    auto next = all.begin();
    for (stbtt_vertex& point : result.points) {
        if (point.type == STBTT_vcurve) {
            point.cx = whole(next->x);
            point.cy = whole((next++)->y);
        }
        point.x = whole(next->x);
        point.y = whole((next++)->y);
    }
    return result;
}

struct extent {
    int left;
    int bottom;
    int right;
    int top;
};

extent extent_of(std::span<const stbtt_vertex> outline) {
    extent result{outline.front().x, outline.front().y, outline.front().x, outline.front().y};
    const auto add = [&](int x, int y) {
        result = {std::min(result.left, x), std::min(result.bottom, y), std::max(result.right, x),
                  std::max(result.top, y)};
    };
    for (const stbtt_vertex& point : outline) {
        add(point.x, point.y);
        if (point.type == STBTT_vcurve)
            add(point.cx, point.cy);
    }
    return result;
}

// The scales are pixels in one of the numbers of the extent.
letter_box pixels_around(const extent& numbers, float scale_x, float scale_y, float shift) {
    // The rounding of an outline leaves less than this in a row or a column that should be empty.
    constexpr float nothing = 1.0F / 128;
    const auto least = [](float value) { return static_cast<int>(std::floor(value + nothing)); };
    const auto most = [](float value) { return static_cast<int>(std::ceil(value - nothing)); };
    letter_box result{least(static_cast<float>(numbers.left) * scale_x + shift),
                      -most(static_cast<float>(numbers.top) * scale_y),
                      most(static_cast<float>(numbers.right) * scale_x + shift),
                      -least(static_cast<float>(numbers.bottom) * scale_y)};
    result.right = std::max(result.right, result.left + 1);
    result.bottom = std::max(result.bottom, result.top + 1);
    return result;
}

} // namespace

struct truetype::reader {
    stbtt_fontinfo font{};

    [[nodiscard]] fine_outline outline(const letter_shape& letter, call_memory& memory) const;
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
    result.em = ttUSHORT(reader_->font.data + reader_->font.head + 18);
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

letter_box truetype::unit_box(uint32_t letter) const {
    extent units{};
    if (letter == 0 || stbtt_GetGlyphBox(&reader_->font, static_cast<int>(letter), &units.left, &units.bottom,
                                         &units.right, &units.top) == 0)
        return {};
    return {units.left, -units.top, units.right, -units.bottom};
}

fine_outline truetype::reader::outline(const letter_shape& letter, call_memory& memory) const {
    stbtt_fontinfo opened = font;
    opened.userdata = &memory;
    stbtt_vertex* first = nullptr;
    const int count = stbtt_GetGlyphShape(&opened, static_cast<int>(letter.index), &first);
    const std::span points{first, static_cast<size_t>(std::max(count, 0))};
    if (points.empty() || (!letter.heights.active() && letter.growth == 0))
        return {{points.begin(), points.end()}, 1};
    return finish(points, letter.heights.map(ends_of(points)), letter);
}

letter_box truetype::rough_box(const letter_shape& letter) const {
    extent units{};
    if (stbtt_GetGlyphBox(&reader_->font, static_cast<int>(letter.index), &units.left, &units.bottom, &units.right,
                          &units.top) == 0)
        return {};
    letter_box result = pixels_around(units, letter.scale_x, letter.heights.scale(), letter.shift);
    // A corner moves by up to twice the growth, and a height by up to two rows.
    const int across = static_cast<int>(std::ceil(2 * letter.growth * letter.scale_x));
    const int down = static_cast<int>(std::ceil(2 * letter.growth * letter.heights.scale()));
    result.left -= across;
    result.right += across;
    result.top -= down + (letter.heights.active() ? 2 : 0);
    result.bottom += down + (letter.heights.active() ? 1 : 0);
    return result;
}

letter_box truetype::box(const letter_shape& letter) const {
    call_memory memory;
    const auto outline = reader_->outline(letter, memory);
    if (outline.points.empty())
        return {};
    return pixels_around(extent_of(outline.points), letter.scale_x / outline.parts,
                         letter.heights.scale() / outline.parts, letter.shift);
}

void truetype::draw(const letter_shape& letter, const letter_box& box, std::span<uint8_t> pixels) const {
    // With the 0.35 pixels that stb takes itself, a pixel of a small letter is wrong by up to a third.
    constexpr float curve_error = 0.01F;
    call_memory memory;
    auto outline = reader_->outline(letter, memory);
    const float scale_x = letter.scale_x / outline.parts;
    const float scale_y = letter.heights.scale() / outline.parts;
    // stb takes one error for both directions and measures it at the smaller scale.
    const auto [smaller, larger] = std::minmax(scale_x, scale_y);
    stbtt__bitmap output{box.width(), box.height(), box.width(), pixels.data()};
    stbtt_Rasterize(&output, curve_error * smaller / larger, outline.points.data(),
                    static_cast<int>(outline.points.size()), scale_x, scale_y, letter.shift, 0, box.left, box.top, 1,
                    &memory);
}

} // namespace khaoz::render::text
