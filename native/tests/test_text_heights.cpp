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

constexpr int flat_letters = 1082;
constexpr int round_letters = 1102;
constexpr int capitals = 1456;
constexpr int ascenders = 1536;
constexpr int descenders = -416;

// The lines of Noto Serif in the weights 550 and 650, both 88 percent wide, and of Rosario 600.
constexpr text::letter_lines serif{1000, -234, 536, 547, 714, 714, 760, 16};
constexpr text::letter_lines heavy_serif{1000, -231, 536, 548, 714, 714, 760, 18};
constexpr text::letter_lines sans{1000, -216, 497, 509, 697, 730, 765, 18};
// The first one again, its capitals drawn higher.
constexpr text::letter_lines high_serif{1000, -234, 536, 547, 714, 757, 760, 16};

float row_of(float size, const text::letter_lines& lines, int height) {
    const float scale = size / static_cast<float>(lines.em);
    return text::height_fit{lines, scale}.map(std::array{0, height}).pixels(height);
}

} // namespace

TEST_SUITE("TextHeights") {
    TEST_CASE("Small letters and capitals have as many rows as in browsers") {
        struct measured {
            const char* font;
            text::letter_lines lines;
            // From 12 to 18 pixels.
            std::array<int, 7> small;
            std::array<int, 7> capital;
        };
        const std::array fonts{
            measured{"Noto Serif 550", serif, {7, 7, 8, 8, 9, 10, 10}, {9, 9, 10, 11, 12, 13, 13}},
            measured{"Noto Serif 650", heavy_serif, {7, 7, 8, 9, 9, 10, 10}, {9, 9, 10, 11, 12, 13, 13}},
            measured{"Rosario 600", sans, {6, 7, 7, 8, 8, 9, 9}, {9, 10, 10, 11, 12, 13, 13}},
            measured{"high capitals", high_serif, {7, 7, 8, 8, 9, 10, 10}, {9, 10, 11, 11, 12, 13, 14}},
        };
        for (const auto& font : fonts) {
            CAPTURE(font.font);
            for (size_t index = 0; index < font.small.size(); ++index) {
                const auto size = static_cast<float>(12 + index);
                CAPTURE(size);
                CHECK(row_of(size, font.lines, font.lines.round_small) == static_cast<float>(font.small[index]));
                CHECK(row_of(size, font.lines, font.lines.capital) == static_cast<float>(font.capital[index]));
            }
        }
    }

    TEST_CASE("Up to 18 pixels what ends on no row of its own follows the line below it") {
        for (const float size : {12.0F, 13.0F, 15.0F, 17.0F, 18.0F}) {
            CAPTURE(size);
            const float unit = size / 1000;
            const float small = row_of(size, sans, sans.round_small);
            CHECK(row_of(size, sans, sans.flat_small) == doctest::Approx(small * 497 / 509));
            const float moved = row_of(size, sans, sans.capital) - 730 * unit;
            CHECK(row_of(size, sans, sans.figure) == doctest::Approx(697 * unit + moved));
            CHECK(row_of(size, sans, sans.ascender) == doctest::Approx(765 * unit + moved));
            CHECK(row_of(size, sans, sans.descender) == doctest::Approx(-216 * unit));
        }
        // The size times the scale of a display may miss 18 by a rounding.
        CHECK(row_of(18.0002F, sans, sans.figure) == doctest::Approx(row_of(18, sans, sans.figure)).epsilon(0.001));
        CHECK(row_of(24, sans, sans.figure) == 17);
        CHECK(row_of(24, sans, sans.ascender) == 19);
        CHECK(row_of(24, sans, sans.descender) == -5);
    }

    TEST_CASE("Thickening raises the fitted heights before rounding to whole rows") {
        constexpr std::array sizes{30.0F, 32.0F, 34.0F, 36.0F};
        constexpr std::array small{17, 18, 19, 20};
        constexpr std::array capital{22, 23, 25, 26};
        constexpr std::array tall{23, 25, 26, 28};
        for (size_t index = 0; index < sizes.size(); ++index) {
            CAPTURE(sizes[index]);
            CHECK(row_of(sizes[index], serif, serif.flat_small) == static_cast<float>(small[index]));
            CHECK(row_of(sizes[index], serif, serif.capital) == static_cast<float>(capital[index]));
            CHECK(row_of(sizes[index], serif, serif.ascender) == static_cast<float>(tall[index]));
        }
        CHECK(row_of(19, serif, serif.flat_small) == row_of(18, serif, serif.round_small));
    }

    TEST_CASE("No size has fewer rows than a smaller one") {
        // The round letters of the last font end so high that only the smaller sizes round them up.
        for (const auto& lines : {serif, heavy_serif, sans, text::font{shipped_file()}.lines(),
                                  text::letter_lines{1000, -200, 500, 518, 690, 700, 740, 27}}) {
            CAPTURE(lines.flat_small);
            for (int sixteenths = 304; sixteenths < 960; ++sixteenths) {
                const float size = static_cast<float>(sixteenths) / 16;
                CHECK(row_of(size, lines, lines.capital) - row_of(size, lines, lines.flat_small) >= 2);
            }
            for (const int height : {lines.flat_small, lines.figure, lines.capital, lines.ascender}) {
                CAPTURE(height);
                // Figures and tall letters may end within a row, and then on the nearest one.
                const float soft = height == lines.flat_small || height == lines.capital ? 0.001F : 0.5F;
                float below = 0;
                for (int sixteenths = 64; sixteenths < 960; ++sixteenths) {
                    const float size = static_cast<float>(sixteenths) / 16;
                    CAPTURE(size);
                    const float rows = row_of(size, lines, height);
                    CHECK(rows >= below - soft);
                    below = std::max(below, rows);
                }
            }
        }
    }

    TEST_CASE("A letter that outgrows the fitted rows never gets lower") {
        // An ascender of 0.76 em has 32 rows at 42.1 pixels.
        CHECK(row_of(42.1F, serif, serif.capital) == 31);
        CHECK(row_of(42.2F, serif, serif.capital) == 31);
        CHECK(row_of(42.2F, serif, serif.descender) == -10);
        CHECK(row_of(50, serif, serif.capital) == doctest::Approx(50 * 0.714F));
        CHECK(row_of(50, serif, serif.descender) == doctest::Approx(50 * -0.234F));

        const text::font face{shipped_file()};
        for (const char32_t code : {U'H', U'd', U'x', U'8'}) {
            CAPTURE(static_cast<uint32_t>(code));
            for (const float thicken : {0.0F, 0.45F}) {
                CAPTURE(thicken);
                int below = 0;
                for (int tenths = 400; tenths <= 500; ++tenths) {
                    const float size = static_cast<float>(tenths) / 10;
                    CAPTURE(size);
                    const float scale = face.scale(size);
                    const float growth = face.growth(size, thicken);
                    const int rows = draw(face, {.index = face.find(code).index,
                                                 .scale_x = scale,
                                                 .heights = text::height_fit{face.lines(), scale, growth},
                                                 .shift = 0,
                                                 .growth = growth})
                                         .rows();
                    CHECK(rows >= below);
                    CHECK((below == 0 || rows <= below + 1));
                    below = rows;
                }
            }
        }
    }

    TEST_CASE("The lines of a font come from its letters") {
        auto file = font_file::read(shipped_file());
        const auto lines = text::font{shipped_file()}.lines();
        CHECK(std::array{lines.em, lines.descender, lines.flat_small, lines.round_small, lines.figure, lines.capital,
                         lines.ascender, lines.reach} ==
              std::array{2048, descenders, flat_letters, round_letters, capitals, capitals, ascenders, 30});

        const auto set_top = [&](char32_t code, uint32_t top) {
            const uint32_t index = text::font{shipped_file()}.find(code).index;
            const bytes& places = file["loca"];
            const bool wide = u16(file["head"], 50) != 0;
            const size_t start = wide ? u32(places, size_t{4} * index) : size_t{2} * u16(places, size_t{2} * index);
            put16(file["glyf"], start + 8, top);
        };
        set_top(U'7', 1300);
        CHECK(text::font{file.write()}.lines().figure == 1300);
        // One round letter that is drawn higher or lower does not move the others.
        set_top(U'e', 1190);
        set_top(U'r', 1085);
        CHECK(text::font{file.write()}.lines().round_small == round_letters);
    }

    TEST_CASE("Small text ends on whole pixels and keeps its baseline and its width") {
        const text::font face{shipped_file()};
        for (int halves = 11; halves <= 85; ++halves) {
            const float size = static_cast<float>(halves) / 2;
            CAPTURE(size);
            const float scale = face.scale(size);
            const text::height_fit fitted{face.lines(), scale};
            const text::height_fit exact{{}, scale};
            const auto capital = draw(face, U'E', fitted);
            CHECK(static_cast<float>(capital.rows()) == row_of(size, face.lines(), capitals));
            CHECK(capital.box.bottom == 0);
            const auto small = draw(face, U'z', fitted);
            CHECK(small.box.bottom == 0);
            const auto round = draw(face, U'o', fitted);
            const auto tall = draw(face, U'd', fitted);

            // Both bars are equally thick, so an edge between two rows would make one of them paler.
            const auto paler = [](const drawn_letter& letter, float top, float bottom) {
                return letter.ink(letter.rows() - 1, letter.column(bottom)) - letter.ink(0, letter.column(top));
            };
            if (size >= 8)
                CHECK(std::abs(paler(capital, 0.5F, 0.5F)) < 0.02F);
            if (size <= 18) {
                CHECK(static_cast<float>(round.rows()) == row_of(size, face.lines(), round_letters));
                CHECK(small.rows() == round.rows());
                if (size >= 8)
                    CHECK(paler(small, 0.35F, 0.65F) < 0.22F);
            } else {
                const auto rows = [&](int height) {
                    const float growth = 0.0106F * size * std::min(1.0F, (size - 18) / 2);
                    return static_cast<int>(std::floor(static_cast<float>(height) * scale + growth + 0.625F));
                };
                CHECK(capital.rows() == rows(capitals));
                CHECK(small.rows() == rows(flat_letters));
                CHECK(tall.rows() == rows(ascenders));
                CHECK(std::abs(paler(small, 0.35F, 0.65F)) < 0.02F);
                CHECK(round.rows() == small.rows() + 1);
                CHECK(round.darkest(0) > 0);
                CHECK(round.darkest(0) < 0.5F);
            }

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

    TEST_CASE("The rough box covers capitals that go up with very low small letters") {
        const text::font face{shipped_file()};
        auto lines = face.lines();
        lines.flat_small = lines.round_small = 380;
        const float scale = face.scale(12.2F);
        const text::height_fit fitted{lines, scale};
        const auto capital = draw(face, U'E', fitted);
        REQUIRE(static_cast<float>(capital.rows()) > static_cast<float>(capitals) * scale + 2);
        CHECK(face.outlines().rough_box({face.find(U'E').index, scale, fitted, 0.25F}).top <= capital.box.top);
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
        // The figures of the second font end shortly above its small letters.
        for (const auto& lines :
             {text::font{shipped_file()}.lines(), text::letter_lines{1000, -200, 500, 510, 528, 700, 740, 15}}) {
            const std::array all{lines.descender, 0, lines.round_small, lines.flat_small, lines.figure, lines.capital,
                                 lines.ascender};
            for (int halves = 16; halves < 80; ++halves) {
                CAPTURE(halves);
                const float scale = static_cast<float>(halves) / 2 / static_cast<float>(lines.em);
                const auto heights = text::height_fit{lines, scale}.map(all);
                CHECK(heights.pixels(0) == 0);
                for (int height = -lines.em / 4; height < lines.em; ++height) {
                    REQUIRE(heights.pixels(height) <= heights.pixels(height + 1));
                    REQUIRE(std::abs(heights.pixels(height) - static_cast<float>(height) * scale) < 1.2F);
                }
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
        CHECK(fitted.map(std::array{0, round_letters}).pixels(round_letters) == 7);
        const auto capital = fitted.map(std::array{0, 700, capitals});
        CHECK(capital.pixels(capitals) == 9);
        CHECK(capital.pixels(static_cast<int>(half)) == near(4.5F));
        CHECK(capital.pixels(round_letters) == near(9 * static_cast<float>(round_letters) / capitals));
        const auto dash = fitted.map(std::array{500, 700});
        CHECK(dash.pixels(700) == near(700 * scale));
        // A letter that ends a little beside its line still belongs to it.
        CHECK(fitted.map(std::array{-20, round_letters + 20}).pixels(round_letters) == 7);
        CHECK(fitted.map(std::array{0, flat_letters}).pixels(round_letters) == 7);

        // Figures so close to the capitals share their row, also where it is the next one for the capitals alone.
        constexpr text::letter_lines close{1000, -200, 500, 510, 706, 714, 760, 15};
        constexpr float size = 20;
        CHECK(row_of(size, close, close.figure) == 14);
        CHECK(row_of(size, close, close.capital) == near(14 + 0.008F * size));
    }

    TEST_CASE("Large text, tiny text and a font without small letters keep their exact heights") {
        const auto holds_exactly = [](const text::font& face, float size) {
            constexpr std::array all{descenders, 0, flat_letters, capitals, ascenders};
            const auto heights = text::height_fit{face.lines(), face.scale(size)}.map(all);
            for (const int height : all)
                CHECK(heights.pixels(height) == static_cast<float>(height) * face.scale(size));
        };
        // Its ascender has 32 rows at 42.7 pixels, and every letter has grown to its last rows at 45.
        holds_exactly(text::font{shipped_file()}, 45);
        holds_exactly(text::font{shipped_file()}, 1.25F);

        const auto never_fitted = [&](const text::font& face) {
            holds_exactly(face, 12);
            // It grows by the same on all sides, so no line holds it either.
            CHECK(!text::height_fit{face.lines(), face.scale(12), 20}.active());
        };
        const text::font icons{icon_file(true)};
        REQUIRE(!icons.has(U'x'));
        REQUIRE(icons.has(U'H'));
        never_fitted(icons);
        CHECK(icons.capital_height(12) == doctest::Approx(static_cast<float>(capitals) * icons.scale(12)));

        const text::font alone{icon_file()};
        REQUIRE(!alone.has(U'H'));
        REQUIRE(alone.lines().flat_small == 0);
        never_fitted(alone);
        CHECK(alone.capital_height(12) == doctest::Approx(alone.metrics(12).ascent / 2).epsilon(0.001));
    }
}
