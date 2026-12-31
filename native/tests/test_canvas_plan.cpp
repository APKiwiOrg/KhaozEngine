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
        display.read(rows);
        const auto output = display.instances();
        REQUIRE(output.size() == 2);
        CHECK(output[0].bounds == vector{1, 2, 4, 6});
        CHECK(output[0].color == vector{1, 0, 0, 0.5F});
        CHECK(output[1].bounds == vector{-2, 4, 6, 5});
    }

    TEST_CASE("A refused box identifies its first bad row and rule") {
        const auto good = box({1, 2, 3, 4});
        const auto infinity = std::numeric_limits<float>::infinity();
        const std::array cases{std::pair{khaoz_canvas_row{}, KHAOZ_CANVAS_REASON_KIND},
                               std::pair{box({1, infinity, 3, 4}), KHAOZ_CANVAS_REASON_NONFINITE},
                               std::pair{box({1, 2, -3, 4}), KHAOZ_CANVAS_REASON_NEGATIVE_SIZE}};
        plan display;
        display.read(std::array{good, good});
        REQUIRE(display.instances().size() == 2);
        for (const auto& [row, reason] : cases) {
            try {
                display.read(std::array{good, row});
                FAIL_CHECK("Invalid canvas input was accepted");
            } catch (const input_failure& failure) {
                CHECK(failure.row == 1);
                CHECK(failure.reason == reason);
            }
        }
    }
}
