#include "render/text/contour.hpp"
#include "text_test_font.hpp"
#include "text_test_letter.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cmath>
#include <vector>

namespace {

using namespace khaoz::test::text;
namespace text = khaoz::render::text;

struct pair {
    drawn_letter exact;
    drawn_letter thick;
};

struct weight {
    float size;
    float thicken;
};

pair draw_both(const text::font& face, char32_t code, const weight& of) {
    const float scale = face.scale(of.size);
    const float growth = face.growth(of.size, of.thicken);
    return {draw(face, code, {face.lines(), scale}), draw(face, code, {face.lines(), scale, growth}, growth)};
}

float across(const drawn_letter& letter, int row) {
    float result = 0;
    for (int column = 0; column < letter.box.width(); ++column)
        result += letter.ink(row, column);
    return result;
}

struct place {
    float across;
    // How much of the height counts, from the top.
    float part;
};

float down(const drawn_letter& letter, const place& at) {
    const int rows = static_cast<int>(at.part * static_cast<float>(letter.box.height()));
    float result = 0;
    for (int row = 0; row < rows; ++row)
        result += letter.ink(row, letter.column(at.across));
    return result;
}

// How light the clearest gap between two strokes above each other is, against the paler one of them.
float opening(const drawn_letter& letter) {
    float best = 0;
    for (int column = 0; column < letter.box.width(); ++column) {
        for (int row = 1; row + 1 < letter.box.height(); ++row) {
            float above = 0;
            float below = 0;
            for (int other = 0; other < letter.box.height(); ++other)
                (other < row ? above : below) = std::max(other < row ? above : below, letter.ink(other, column));
            best = std::max(best, std::min(above, below) - letter.ink(row, column));
        }
    }
    return best;
}

} // namespace

TEST_SUITE("TextStrokes") {
    TEST_CASE("Each stroke gets wider by the number, to both sides, and no letter gets higher") {
        const text::font face{shipped_file()};
        for (const float size : {12.0F, 13.5F, 16.0F, 24.0F, 42.0F, 60.0F, 90.0F}) {
            for (const float thicken : {0.2F, 0.45F}) {
                CAPTURE(size);
                CAPTURE(thicken);
                const auto near = [](float value) { return doctest::Approx(value).epsilon(0.02); };
                const auto stem = draw_both(face, U'l', {size, thicken});
                const int middle = stem.exact.rows() / 2;
                CHECK(stem.thick.rows() == stem.exact.rows());
                CHECK(stem.thick.box.bottom == 0);
                CHECK(across(stem.thick, middle) - across(stem.exact, middle) == near(thicken));
                const auto center = [&](const drawn_letter& letter) {
                    float sum = 0;
                    for (int column = 0; column < letter.box.width(); ++column)
                        sum += letter.ink(middle, column) * static_cast<float>(letter.box.left + column);
                    return sum / across(letter, middle);
                };
                CHECK(std::abs(center(stem.thick) - center(stem.exact)) < 0.12F);
                const auto height = [](const drawn_letter& letter) {
                    return down(letter, {0.5F, 1}) / letter.ink(letter.rows() / 2, letter.box.width() / 2);
                };
                CHECK(height(stem.thick) == near(height(stem.exact)));

                // It ends on no line of the font, so it grows up and down alike.
                const auto dash = draw_both(face, U'-', {size, thicken});
                const auto height_of = [](const drawn_letter& letter) { return down(letter, {0.5F, 1}); };
                const auto middle_row = [&](const drawn_letter& letter) {
                    float sum = 0;
                    for (int row = 0; row < letter.box.height(); ++row)
                        sum += letter.ink(row, letter.box.width() / 2) * static_cast<float>(letter.box.top + row);
                    return sum / height_of(letter);
                };
                CHECK(height_of(dash.thick) - height_of(dash.exact) == near(thicken));
                CHECK(std::abs(middle_row(dash.thick) - middle_row(dash.exact)) < 0.15F);

                const auto bar = draw_both(face, U'T', {size, thicken});
                const auto left_arm = [](const drawn_letter& letter) { return down(letter, {0.25F, 0.5F}); };
                // A bar gets a little less, because the letter keeps its height.
                CHECK(left_arm(bar.thick) - left_arm(bar.exact) <= thicken + 0.01F);
                CHECK(left_arm(bar.thick) - left_arm(bar.exact) >= thicken * 0.85F);
            }
        }
    }

    TEST_CASE("Small letters keep their openings") {
        const text::font face{shipped_file()};
        for (const float size : {12.0F, 13.0F, 14.0F}) {
            for (const char32_t code : {U'e', U'a', U'8', U'B', U's', U'g', U'\u00e4', U'\u00f6', U'i'}) {
                CAPTURE(size);
                CAPTURE(static_cast<uint32_t>(code));
                CHECK(opening(draw_both(face, code, {size, 0.45F}).thick) > 0.5F);
                CHECK(opening(draw_both(face, code, {size, 16}).thick) > 0.35F);
            }
        }
    }

    TEST_CASE("A stroke gets wider by at most a twenty-fourth of the size") {
        const text::font face{shipped_file()};
        const float em = 1 / face.scale(1);
        CHECK(face.growth(12, 0) == 0);
        CHECK(face.growth(12, 0.3F) == doctest::Approx(0.3F / 12 * em / 2));
        CHECK(face.growth(12, 0.5F) == doctest::Approx(em / 48));
        CHECK(face.growth(12, 0.6F) == doctest::Approx(em / 48));
        CHECK(face.growth(24, 0.6F) == doctest::Approx(0.6F / 24 * em / 2));
        CHECK(face.growth(1e-44F, 16) == doctest::Approx(em / 48));
    }

    TEST_CASE("The rough box covers a thicker letter") {
        const text::font face{shipped_file()};
        for (const float size : {9.0F, 14.0F, 30.0F, 80.0F}) {
            for (const char32_t code : U"AWMNvw4%&@gj-.") {
                if (code == 0)
                    continue;
                CAPTURE(size);
                CAPTURE(static_cast<uint32_t>(code));
                const float growth = face.growth(size, 16);
                const text::letter_shape shape{
                    face.find(code).index, face.scale(size), {face.lines(), face.scale(size), growth}, 0.75F, growth};
                const auto rough = face.outlines().rough_box(shape);
                const auto box = face.outlines().box(shape);
                CHECK(rough.left <= box.left);
                CHECK(rough.top <= box.top);
                CHECK(rough.right >= box.right);
                CHECK(rough.bottom >= box.bottom);
            }
        }
    }

    TEST_CASE("A contour grows by the distance and a hole shrinks by it") {
        // The first point again at the end, and one point twice, as fonts have them.
        text::contour ink{{0, 100}, {100, 100}, {100, 100}, {100, 0}, {0, 0}, {0, 100}};
        text::grow(ink, 5);
        CHECK(ink == text::contour{{-5, 105}, {105, 105}, {105, 105}, {105, -5}, {-5, -5}, {-5, 105}});
        text::contour hole{{20, 20}, {80, 20}, {80, 80}, {20, 80}};
        text::grow(hole, 5);
        CHECK(hole == text::contour{{25, 25}, {75, 25}, {75, 75}, {25, 75}});
        text::contour line{{0, 0}, {10, 0}};
        text::grow(line, 5);
        CHECK(line == text::contour{{0, 0}, {10, 0}});
    }

    TEST_CASE("A sharp corner stays near and an edge without length vanishes") {
        text::contour needle{{0, 0}, {1, 100}, {2, 0}};
        text::grow(needle, 5);
        CHECK(needle[1].y > 100);
        CHECK(needle[1].y <= 110);

        // Both sides of a narrow notch move by the distance, so its ground comes up by much more.
        text::contour notch{{0, 100}, {40, 100}, {50, 0}, {60, 100}, {100, 100}, {100, -50}, {0, -50}};
        text::grow(notch, 2);
        CHECK(notch[2].x == doctest::Approx(50));
        CHECK(notch[2].y == doctest::Approx(2 * std::hypot(10, 100) / 10));

        // The hole of an "e" has a short edge beside its corner. It vanishes, and the long ones still move evenly.
        text::contour hole{{0, 0}, {100, 0}, {100, 3}, {90, 60}, {0, 60}};
        text::grow(hole, 10);
        CHECK(hole[0] == text::contour_point{10, 10});
        CHECK(hole[1].y == doctest::Approx(10));
        CHECK(hole[1] == hole[2]);
        CHECK(hole[2].x > 87);
        CHECK(hole[2].x < 90);
        CHECK(hole[3].y == doctest::Approx(50));
    }
}
