#include "render/text/font.hpp"
#include "text_test_font.hpp"
#include "text_test_letter.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <vector>

namespace {

using namespace khaoz::test::text;
namespace text = khaoz::render::text;

constexpr int small_letters = 1082;
constexpr int capitals = 1456;
constexpr int ascenders = 1536;
constexpr int descenders = -416;

} // namespace

TEST_SUITE("TextHeights") {
    TEST_CASE("Small text ends on whole pixels and keeps its baseline and its width") {
        const text::font face{shipped_file()};
        for (int halves = 11; halves <= 85; ++halves) {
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
            if (size >= 8) {
                CHECK(std::abs(capital.ink(0, capital.column(0.5F)) -
                               capital.ink(capital.rows() - 1, capital.column(0.5F))) < 0.02F);
                CHECK(std::abs(small.ink(0, small.column(0.35F)) - small.ink(small.rows() - 1, small.column(0.65F))) <
                      0.02F);
            }

            const auto round = draw(face, U'o', fitted);
            CHECK(round.rows() == small.rows() + 1);
            CHECK(round.darkest(0) > 0);
            CHECK(round.darkest(0) < 0.5F);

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
        for (int halves = 17; halves <= 70; ++halves) {
            CAPTURE(halves);
            const float scale = face.scale(static_cast<float>(halves) / 2);
            const int letter_top = draw(face, U'z', {face.lines(), scale}).rows();
            for (const char32_t code : {U'\u00e4', U'\u00f6', U'\u00fc', U'i', U'j'}) {
                CAPTURE(static_cast<uint32_t>(code));
                const auto letter = draw(face, code, {face.lines(), scale});
                float dots = 0;
                float gap = 1;
                for (int row = 0; row < letter.rows() - letter_top; ++row) {
                    dots = std::max(dots, letter.darkest(row));
                    if (dots > 0.4F)
                        gap = std::min(gap, letter.darkest(row));
                }
                CHECK(dots - gap > 0.35F);
            }
        }
    }

    TEST_CASE("A height never passes another one and moves by little more than a pixel") {
        const text::font face{shipped_file()};
        constexpr std::array all{descenders, 0, small_letters, capitals, ascenders};
        for (const float size : {8.0F, 10.0F, 12.0F, 14.0F, 16.5F, 20.0F, 33.0F, 42.0F}) {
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
        const float scale = face.scale(12.8F);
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
        const float scale = face.scale(12);
        const auto heights = text::height_fit{face.lines(), scale}.map(std::array{0, figures});
        CHECK(static_cast<float>(figures) * scale == doctest::Approx(7.617F).epsilon(0.001));
        CHECK(heights.pixels(figures) == 8);
    }

    TEST_CASE("Large text, tiny text and a font without small letters keep their exact heights") {
        const auto holds_exactly = [](const text::font& face, float size) {
            constexpr std::array all{descenders, 0, small_letters, capitals, ascenders};
            const auto heights = text::height_fit{face.lines(), face.scale(size)}.map(all);
            for (const int height : {descenders, 0, small_letters, capitals, ascenders})
                CHECK(heights.pixels(height) == static_cast<float>(height) * face.scale(size));
        };
        holds_exactly(text::font{shipped_file()}, 43);
        holds_exactly(text::font{shipped_file()}, 1.25F);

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
        holds_exactly(icons, 12);
        CHECK(icons.capital_height(12) == doctest::Approx(static_cast<float>(capitals) * icons.scale(12)));

        // Only the last letter of the segment is left, so there are no capitals and no figures either.
        put16(characters, segment + doubled + 2, U'w');
        const text::font alone{file.write()};
        REQUIRE(!alone.has(U'H'));
        REQUIRE(alone.lines().count == 0);
        holds_exactly(alone, 12);
        CHECK(alone.capital_height(12) == doctest::Approx(alone.metrics(12).ascent / 2).epsilon(0.001));
    }
}
