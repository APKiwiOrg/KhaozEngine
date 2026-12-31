#include "render/text/font.hpp"
#include "text_test_font.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <vector>

namespace {

using namespace khaoz::test::text;
namespace text = khaoz::render::text;

struct drawn_letter {
    text::letter_box box;
    std::vector<uint8_t> pixels;

    [[nodiscard]] int rows() const { return -box.top; }
    [[nodiscard]] int at(int row, float across) const {
        const auto width = static_cast<size_t>(box.width());
        return pixels[static_cast<size_t>(row) * width + static_cast<size_t>(across * static_cast<float>(width))];
    }
    [[nodiscard]] int darkest(int row) const {
        const auto first = pixels.begin() + static_cast<std::ptrdiff_t>(row) * box.width();
        return *std::max_element(first, first + box.width());
    }
};

drawn_letter draw(const text::font& face, char32_t code, const text::height_fit& heights) {
    const text::letter_shape shape{face.find(code).index, heights.scale(), heights, 0.25F};
    drawn_letter result{face.outlines().box(shape), {}};
    result.pixels.resize(static_cast<size_t>(result.box.width()) * static_cast<size_t>(result.box.height()));
    face.outlines().draw(shape, result.box, result.pixels);
    return result;
}

constexpr int small_letters = 1082;
constexpr int capitals = 1456;
constexpr int ascenders = 1536;
constexpr int descenders = -416;

} // namespace

TEST_SUITE("TextHeights") {
    TEST_CASE("Small text ends on whole pixels and keeps its baseline and its width") {
        const text::font face{shipped_file()};
        for (int halves = 12; halves <= 100; ++halves) {
            const float size = static_cast<float>(halves) / 2;
            CAPTURE(size);
            const float scale = face.scale(size);
            const text::height_fit fitted{face.lines(), scale};
            const text::height_fit exact{{}, scale};
            const auto rows = [&](int height) {
                const float pixels = static_cast<float>(height) * scale;
                return static_cast<int>(pixels - std::floor(pixels) >= 0.375F ? std::ceil(pixels) : std::floor(pixels));
            };
            const auto rows_over_small = [&](int height) {
                const bool two = static_cast<float>(height - small_letters) * scale >= 1.5F;
                return std::max(rows(height), two ? rows(small_letters) + 2 : 0);
            };
            const auto capital = draw(face, U'E', fitted);
            CHECK(capital.rows() == rows_over_small(capitals));
            CHECK(capital.box.bottom == 0);
            const auto small = draw(face, U'z', fitted);
            CHECK(small.rows() == rows(small_letters));
            CHECK(small.box.bottom == 0);
            CHECK(draw(face, U'd', fitted).rows() == rows_over_small(ascenders));

            // Both bars are equally thick, so an edge between two rows would make one of them paler.
            if (size >= 9) {
                CHECK(std::abs(capital.at(0, 0.5F) - capital.at(capital.rows() - 1, 0.5F)) <= 4);
                CHECK(std::abs(small.at(0, 0.35F) - small.at(small.rows() - 1, 0.65F)) <= 4);
            }

            const auto round = draw(face, U'o', fitted);
            CHECK(round.rows() == small.rows() + 1);
            CHECK(round.darkest(0) > 0);
            CHECK(round.darkest(0) < 128);

            for (const char32_t code : {U'E', U'z', U'o', U'p', U'\u00d6'}) {
                const auto free = draw(face, code, exact);
                const auto held = draw(face, code, fitted);
                CHECK(held.box.left == free.box.left);
                CHECK(held.box.right == free.box.right);
                const auto rough = face.outlines().rough_box({face.find(code).index, scale, fitted, 0.25F});
                CHECK(rough.top <= held.box.top);
                CHECK(rough.bottom >= held.box.bottom);
            }
        }
    }

    TEST_CASE("Dots stay apart from the letter below them") {
        const text::font face{shipped_file()};
        for (int size = 10; size <= 40; ++size) {
            CAPTURE(size);
            const float scale = face.scale(static_cast<float>(size));
            const int letter_top = draw(face, U'z', {face.lines(), scale}).rows();
            for (const char32_t code : {U'\u00e4', U'\u00f6', U'\u00fc', U'i', U'j'}) {
                CAPTURE(static_cast<uint32_t>(code));
                const auto letter = draw(face, code, {face.lines(), scale});
                int dots = 0;
                int gap = 255;
                for (int row = 0; row < letter.rows() - letter_top; ++row) {
                    dots = std::max(dots, letter.darkest(row));
                    if (dots > 128)
                        gap = std::min(gap, letter.darkest(row));
                }
                CHECK(dots - gap > 90);
            }
        }
    }

    TEST_CASE("A height never passes another one and moves by little more than a pixel") {
        const text::font face{shipped_file()};
        constexpr std::array all{descenders, 0, small_letters, capitals, ascenders};
        for (const float size : {9.0F, 12.0F, 14.0F, 16.5F, 20.0F, 33.0F, 50.0F}) {
            CAPTURE(size);
            const float scale = face.scale(size);
            const auto heights = text::height_fit{face.lines(), scale}.map(all);
            CHECK(heights.pixels(0) == 0);
            CHECK(heights.pixels(descenders) == std::round(static_cast<float>(descenders) * scale));
            for (int height = -600; height < 2000; ++height) {
                REQUIRE(heights.pixels(height) <= heights.pixels(height + 1));
                REQUIRE(std::abs(heights.pixels(height) - static_cast<float>(height) * scale) < 1.13F);
            }
        }
    }

    TEST_CASE("A letter follows only the lines on which it ends") {
        const text::font face{shipped_file()};
        const float scale = face.scale(15);
        const text::height_fit fitted{face.lines(), scale};
        const auto near = [](float value) { return doctest::Approx(value).epsilon(0.0001); };
        constexpr float half = static_cast<float>(capitals) / 2;
        // Small letters grow at this size and capitals shrink, which bends what stands between.
        CHECK(fitted.map(std::array{0, small_letters}).pixels(small_letters) == 7);
        const auto capital = fitted.map(std::array{0, 700, capitals});
        CHECK(capital.pixels(capitals) == 9);
        CHECK(capital.pixels(static_cast<int>(half)) == near(4.5F));
        CHECK(capital.pixels(small_letters) == near(9 * static_cast<float>(small_letters) / capitals));
        const auto dash = fitted.map(std::array{500, 700});
        CHECK(dash.pixels(700) == near(700 * scale));
        // A round letter ends a little beyond its line and still belongs to it.
        CHECK(fitted.map(std::array{-20, small_letters + 20}).pixels(small_letters) == 7);
    }

    TEST_CASE("Figures that end below the capitals have a line of their own") {
        constexpr int figures = 1300;
        const uint32_t seven = text::font{shipped_file()}.find(U'7').index;
        auto file = font_file::read(shipped_file());
        const bytes& places = file["loca"];
        const bool wide = u16(file["head"], 50) != 0;
        const size_t start = wide ? u32(places, size_t{4} * seven) : size_t{2} * u16(places, size_t{2} * seven);
        put16(file["glyf"], start + 8, figures);
        const text::font face{file.write()};
        const float scale = face.scale(14);
        const auto heights = text::height_fit{face.lines(), scale}.map(std::array{0, figures});
        CHECK(static_cast<float>(figures) * scale == doctest::Approx(7.58F).epsilon(0.001));
        CHECK(heights.pixels(figures) == 8);
    }

    TEST_CASE("Large text, tiny text and a font without small letters keep their exact heights") {
        const auto holds_exactly = [](const text::font& face, float size) {
            constexpr std::array all{descenders, 0, small_letters, capitals, ascenders};
            const auto heights = text::height_fit{face.lines(), face.scale(size)}.map(all);
            for (const int height : {descenders, 0, small_letters, capitals, ascenders})
                CHECK(heights.pixels(height) == static_cast<float>(height) * face.scale(size));
        };
        holds_exactly(text::font{shipped_file()}, 50.5F);
        holds_exactly(text::font{shipped_file()}, 1.5F);

        auto file = font_file::read(shipped_file());
        bytes& characters = file["cmap"];
        const size_t start = u32(characters, 8);
        const size_t doubled = u16(characters, start + 6);
        size_t segment = start + 14;
        while (u16(characters, segment) < U'x')
            segment += 2;
        REQUIRE(u16(characters, segment + doubled + 2) < U'x');
        put16(characters, segment, U'w');
        const text::font icons{file.write()};
        REQUIRE(!icons.has(U'x'));
        REQUIRE(icons.has(U'H'));
        holds_exactly(icons, 14);
    }
}
