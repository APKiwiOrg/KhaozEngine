#include "render/canvas/canvas_plan.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <limits>

using namespace khaoz::render::canvas;

namespace {

khaoz_canvas_row box(const vector& bounds, const vector& color = {}) {
    khaoz_canvas_row row{};
    row.kind = KHAOZ_CANVAS_BOX;
    std::ranges::copy(bounds, row.bounds);
    std::ranges::copy(color, row.color);
    return row;
}

} // namespace

TEST_SUITE("CanvasPlan") {
    TEST_CASE("Drawable rows preserve order and turn box sizes into edges") {
        const std::array rows{box({1, 2, 3, 4}, {1, 0, 0, 0.5F}), box({2, 1, 0, 4}), box({-2, 4, 8, 1}, {0, 1, 0, 1})};
        plan display;
        display.read({rows});
        const auto output = display.instances();
        REQUIRE(output.size() == 2);
        CHECK(output[0].bounds == vector{1, 2, 4, 6});
        CHECK(output[0].color == vector{1, 0, 0, 0.5F});
        CHECK(output[1].bounds == vector{-2, 4, 6, 5});
    }

    TEST_CASE("A box keeps the neighboring pictures in one draw and a sampler change splits the draw") {
        auto image = box({1, 2, 3, 4}, {1, 1, 1, 1});
        image.kind = KHAOZ_CANVAS_PICTURE;
        image.data = 1;
        auto linear_image = image;
        linear_image.data = 2;
        const std::array rows{image, box({2, 1, 3, 4}), image, linear_image};
        const std::array pictures{khaoz_canvas_picture{7, KHAOZ_CANVAS_POINT, 0},
                                  khaoz_canvas_picture{7, KHAOZ_CANVAS_LINEAR, 0}};
        plan display;
        display.read({rows, {}, pictures});
        const auto draws = display.runs();
        REQUIRE(draws.size() == 2);
        CHECK(draws[0].first_instance == 0);
        CHECK(draws[0].count == 3);
        CHECK(draws[0].image.sampler == KHAOZ_CANVAS_POINT);
        CHECK(draws[1].first_instance == 3);
        CHECK(draws[1].count == 1);
        CHECK(draws[1].image.sampler == KHAOZ_CANVAS_LINEAR);
    }

    TEST_CASE("A refused box identifies its first bad row and rule") {
        const auto good = box({1, 2, 3, 4});
        const auto infinity = std::numeric_limits<float>::infinity();
        const std::array cases{std::pair{khaoz_canvas_row{}, KHAOZ_CANVAS_REASON_KIND},
                               std::pair{box({1, infinity, 3, 4}), KHAOZ_CANVAS_REASON_NONFINITE},
                               std::pair{box({1, 2, -3, 4}), KHAOZ_CANVAS_REASON_NEGATIVE_SIZE}};
        plan display;
        const std::array passing{good, good};
        display.read({passing});
        REQUIRE(display.instances().size() == 2);
        for (const auto& [row, reason] : cases) {
            try {
                const std::array failing{good, row};
                display.read({failing});
                FAIL_CHECK("Invalid canvas input was accepted");
            } catch (const input_failure& failure) {
                CHECK(failure.row == 1);
                CHECK(failure.reason == reason);
            }
        }
    }
}
