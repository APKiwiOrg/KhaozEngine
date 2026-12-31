#include "render/text/letter_blur.hpp"
#include "render/text/outer_path.hpp"
#include "text_test_font.hpp"
#include "text_test_letter.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <numeric>
#include <vector>

namespace {

namespace text = khaoz::render::text;
using khaoz::test::text::draw;
using khaoz::test::text::drawn_letter;
using khaoz::test::text::shipped_file;

// In pixels.
struct look {
    float size;
    float outline{};
    float blur{};
};

// Without a line its heights stay exact, so a letter keeps its shape at every size.
text::letter_shape shape_of(const text::font& face, char32_t code, const look& pixels) {
    const float scale = face.scale(pixels.size);
    return {.index = face.find(code).index,
            .scale_x = scale,
            .heights = {{}, scale},
            .shift = 0,
            .outline = pixels.outline / scale,
            .blur = pixels.blur / scale};
}

// From the pen on the baseline.
struct pixel {
    int x;
    int y;
};

float ink_at(const drawn_letter& letter, const pixel& at) {
    return letter.ink(at.y - letter.box.top, at.x - letter.box.left);
}

// What a round pen of this radius covers in a pixel when it runs along a letter, from a picture sixteen times as large.
class round_pen {
  public:
    static constexpr int zoom = 16;

    round_pen(const drawn_letter& large, float radius)
        : left_(large.box.left - reach(radius)), top_(large.box.top - reach(radius)),
          width_(large.box.width() + 2 * reach(radius)), height_(large.box.height() + 2 * reach(radius)),
          covered_(static_cast<size_t>(width_) * static_cast<size_t>(height_)) {
        const float far = radius * zoom;
        for (int row = 0; row < large.box.height(); ++row) {
            for (int column = 0; column < large.box.width(); ++column) {
                if (large.ink(row, column) < 0.5F)
                    continue;
                // Only a pixel at the edge adds something, and the letter itself.
                const bool edge = large.ink(row - 1, column) < 0.5F || large.ink(row + 1, column) < 0.5F ||
                                  large.ink(row, column - 1) < 0.5F || large.ink(row, column + 1) < 0.5F;
                const int rows = edge ? static_cast<int>(far) : 0;
                for (int y = -rows; y <= rows; ++y) {
                    const int half = static_cast<int>(std::sqrt(far * far - static_cast<float>(y * y)));
                    const auto first = covered_.begin() + place(row + y, column - (edge ? half : 0), radius);
                    std::fill_n(first, edge ? 2 * half + 1 : 1, char{1});
                }
            }
        }
    }

    [[nodiscard]] float ink(const pixel& at) const {
        int sum = 0;
        for (int row = at.y * zoom - top_; row < (at.y + 1) * zoom - top_; ++row)
            for (int column = at.x * zoom - left_; column < (at.x + 1) * zoom - left_; ++column)
                if (row >= 0 && row < height_ && column >= 0 && column < width_)
                    sum +=
                        covered_[static_cast<size_t>(row) * static_cast<size_t>(width_) + static_cast<size_t>(column)];
        return static_cast<float>(sum) / (zoom * zoom);
    }

  private:
    static int reach(float radius) { return static_cast<int>(radius * zoom) + 1; }
    [[nodiscard]] std::ptrdiff_t place(int row, int column, float radius) const {
        return std::ptrdiff_t{row + reach(radius)} * width_ + column + reach(radius);
    }

    int left_;
    int top_;
    int width_;
    int height_;
    std::vector<char> covered_;
};

float all_ink(const drawn_letter& letter) {
    return static_cast<float>(std::accumulate(letter.pixels.begin(), letter.pixels.end(), 0)) / 255;
}

} // namespace

TEST_SUITE("TextEdges") {
    TEST_CASE("An outline follows round letters at its width and fills narrow holes") {
        const text::font face{shipped_file()};
        for (const float size : {14.0F, 30.0F}) {
            for (const char32_t code : {U'o', U'e', U's', U'8', U'c', U'.'}) {
                const auto large = draw(face, shape_of(face, code, {size * round_pen::zoom}));
                for (const float width : {0.5F, 2.0F, 5.0F}) {
                    CAPTURE(size);
                    CAPTURE(static_cast<uint32_t>(code));
                    CAPTURE(width);
                    const auto letter = draw(face, shape_of(face, code, {.size = size, .outline = width}));
                    const round_pen expected{large, width};
                    float most = 0;
                    float least = 0;
                    for (int y = letter.box.top - 1; y <= letter.box.bottom; ++y) {
                        for (int x = letter.box.left - 1; x <= letter.box.right; ++x) {
                            const float more = ink_at(letter, {x, y}) - expected.ink({x, y});
                            most = std::max(most, more);
                            least = std::min(least, more);
                        }
                    }
                    CHECK(least > -0.06F);
                    // The ends of a stroke have corners, which stay sharp. Two outlines that meet in the notch of an
                    // eight count a pixel there twice.
                    if (code == U'o' || code == U'8')
                        CHECK(most < (code == U'o' ? 0.12F : 0.35F));
                }
            }
        }
    }

    TEST_CASE("The corners of an outline are sharp up to four times its width") {
        const auto far = [](std::array<text::contour_point, 3> corners) {
            return std::ranges::max(text::path_around(corners, 2), {}, &text::contour_point::y).y - corners[1].y;
        };
        CHECK(far({{{0, 0}, {50, 50}, {100, 0}}}) == doctest::Approx(2 * std::sqrt(2.0F)));
        CHECK(far({{{0, 0}, {10, 38}, {20, 0}}}) == doctest::Approx(2 * std::hypot(10.0F, 38.0F) / 10));
        CHECK(far({{{0, 0}, {10, 39}, {20, 0}}}) < 2);
    }

    TEST_CASE("A blur spreads the ink as a bell curve and loses none") {
        constexpr size_t extent = 101;
        std::vector<uint8_t> pixels(extent * extent);
        const text::blur_size size{4, 2.5F};
        for (size_t y = 46; y < 55; ++y)
            for (size_t x = 46; x < 55; ++x)
                pixels[y * extent + x] = 255;
        text::blur(pixels, extent, size);
        double sum = 0;
        double across = 0;
        double down = 0;
        for (size_t y = 0; y < extent; ++y) {
            for (size_t x = 0; x < extent; ++x) {
                const double ink = pixels[y * extent + x] / 255.0;
                sum += ink;
                across += ink * std::pow(static_cast<double>(x) - 50, 2);
                down += ink * std::pow(static_cast<double>(y) - 50, 2);
            }
        }
        // Nine pixels side by side have a variance of their own.
        constexpr double own = (81 - 1) / 12.0;
        CHECK(sum == doctest::Approx(81).epsilon(0.02));
        CHECK(std::sqrt(across / sum - own) == doctest::Approx(4).epsilon(0.03));
        CHECK(std::sqrt(down / sum - own) == doctest::Approx(2.5).epsilon(0.03));
    }

    TEST_CASE("A blurred letter keeps its place and has room for all of its ink") {
        const text::font face{shipped_file()};
        for (const look& edge : {look{30, 0, 0.5F}, look{30, 0, 2}, look{30, 2, 6}, look{30, 0, 16}}) {
            CAPTURE(edge.outline);
            CAPTURE(edge.blur);
            const auto sharp = draw(face, shape_of(face, U'H', {.size = 30, .outline = edge.outline}));
            const auto soft = draw(face, shape_of(face, U'H', edge));
            const int reach = text::blur_reach(edge.blur);
            CHECK(soft.box.left == sharp.box.left - reach);
            CHECK(soft.box.top == sharp.box.top - reach);
            CHECK(soft.box.right == sharp.box.right + reach);
            CHECK(soft.box.bottom == sharp.box.bottom + reach);
            CHECK(all_ink(soft) == doctest::Approx(all_ink(sharp)).epsilon(0.03));
        }
        const auto none = draw(face, shape_of(face, U'H', {30}));
        const auto hardly = draw(face, shape_of(face, U'H', {.size = 30, .blur = 1e-6F}));
        CHECK(none.pixels == draw(face, shape_of(face, U'H', {.size = 30, .outline = 0})).pixels);
        for (int y = none.box.top; y < none.box.bottom; ++y)
            for (int x = none.box.left; x < none.box.right; ++x)
                CHECK(ink_at(hardly, {x, y}) == ink_at(none, {x, y}));
    }

    TEST_CASE("An outline goes around the fitted and thicker letter") {
        const text::font face{shipped_file()};
        const float scale = face.scale(15);
        const float growth = face.growth(15, 0.45F);
        const text::height_fit fitted{face.lines(), scale, growth};
        for (const char32_t code : {U'E', U'H', U'I'}) {
            CAPTURE(static_cast<uint32_t>(code));
            text::letter_shape shape{
                .index = face.find(code).index, .scale_x = scale, .heights = fitted, .shift = 0, .growth = growth};
            const auto letter = draw(face, shape);
            shape.outline = 2 / scale;
            const auto outlined = draw(face, shape);
            CHECK(outlined.box.top == letter.box.top - 2);
            CHECK(outlined.box.bottom == letter.box.bottom + 2);
            CHECK(outlined.darkest(0) == 1);
            CHECK(outlined.darkest(outlined.box.height() - 1) == 1);
        }
    }

    TEST_CASE("No size makes a letter that cannot be drawn") {
        const text::font face{shipped_file()};
        // At these, an edge used to end just outside of the box, or was too flat for an exact slope.
        const std::vector<std::pair<char32_t, look>> once{
            {U'2', {35.125F}},    {U'z', {34.75F}},        {U'\u00ae', {10}},
            {U'\u00ae', {30, 2}}, {U'\u00ab', {30.5F, 2}}, {U'\u0152', {33.625F, 1}},
        };
        for (const auto& [code, edge] : once) {
            CAPTURE(static_cast<uint32_t>(code));
            auto shape = shape_of(face, code, edge);
            shape.shift = 0;
            CHECK_NOTHROW(draw(face, shape));
        }
        for (const float size : {0.001F, 0.05F, 0.3F, 1.0F})
            for (const float outline : {0.0F, 1.0F})
                for (char32_t code = U'!'; code <= U'~'; ++code) {
                    CAPTURE(size);
                    CAPTURE(outline);
                    CAPTURE(static_cast<uint32_t>(code));
                    CHECK_NOTHROW(draw(face, shape_of(face, code, {size, outline})));
                }
    }

    TEST_CASE("The rough box covers an outline and a shadow") {
        const text::font face{shipped_file()};
        for (const float size : {9.0F, 30.0F}) {
            for (const char32_t code : {U'A', U'M', U'N', U'v', U'4', U'%', U'&', U'j', U'-'}) {
                for (const look& edge : {look{size, 0.5F, 0}, look{size, 6, 0}, look{size, 0, 3}, look{size, 4, 5}}) {
                    CAPTURE(size);
                    CAPTURE(static_cast<uint32_t>(code));
                    CAPTURE(edge.outline);
                    CAPTURE(edge.blur);
                    const auto shape = shape_of(face, code, edge);
                    const auto rough = face.outlines().rough_box(shape);
                    const auto box = draw(face, shape).box;
                    CHECK(rough.left <= box.left);
                    CHECK(rough.top <= box.top);
                    CHECK(rough.right >= box.right);
                    CHECK(rough.bottom >= box.bottom);
                }
            }
        }
    }
}
