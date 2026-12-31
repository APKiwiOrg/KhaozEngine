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

    TEST_CASE("A transformed hairline stays a device pixel and intersects both clips") {
        khaoz_canvas_row scale{};
        scale.kind = KHAOZ_CANVAS_TRANSFORM_BEGIN;
        scale.extra[0] = 2;
        scale.extra[5] = 2;
        auto outer = box({0, 0, 3, 3});
        outer.kind = KHAOZ_CANVAS_CLIP_BEGIN;
        auto inner = outer;
        inner.bounds[0] = 1;
        auto border = box({0, 0, 4, 4});
        border.flags = KHAOZ_CANVAS_SNAP;
        border.parameters[0] = 1;
        khaoz_canvas_row unclip{};
        unclip.kind = KHAOZ_CANVAS_CLIP_END;
        khaoz_canvas_row unscale{};
        unscale.kind = KHAOZ_CANVAS_TRANSFORM_END;

        const std::array rows{scale, outer, inner, border, unclip, unclip, unscale};
        plan display;
        display.read({rows});
        const auto items = display.instances();
        REQUIRE(items.size() == 1);
        CHECK(items[0].geometry == vector{2, 0, 6, 6});
        CHECK(items[0].parameters[0] == 0.5F);
        CHECK(items[0].parameters[1] == 0.5F);
        const auto clips = display.clips();
        REQUIRE(clips.size() == 2);
        CHECK(clips[1].meta[0] == 1);
    }

    TEST_CASE("A mismatched end and an unclosed scope identify the responsible row") {
        auto opening = box({0, 0, 5, 5});
        opening.kind = KHAOZ_CANVAS_CLIP_BEGIN;
        khaoz_canvas_row ending{};
        ending.kind = KHAOZ_CANVAS_CLIP_END;
        plan display;
        const std::array matching{opening, ending};
        display.read({matching});
        ending.kind = KHAOZ_CANVAS_TRANSFORM_END;
        const std::array mismatched{opening, ending};
        const std::array unclosed{opening};
        try {
            display.read({mismatched});
            FAIL_CHECK("Mismatched canvas scope was accepted");
        } catch (const input_failure& failure) {
            CHECK(failure.reason == KHAOZ_CANVAS_REASON_SCOPE);
            CHECK(failure.row == 1);
        }
        try {
            display.read({unclosed});
            FAIL_CHECK("Unclosed canvas scope was accepted");
        } catch (const input_failure& failure) {
            CHECK(failure.reason == KHAOZ_CANVAS_REASON_SCOPE);
            CHECK(failure.row == 0);
        }
    }

    TEST_CASE("An outside shadow expands its recording extent while an inside shadow stays in the box") {
        auto outer = box({4, 5, 6, 7});
        outer.kind = KHAOZ_CANVAS_SHADOW;
        outer.parameters[0] = 2;
        outer.parameters[1] = -1;
        outer.parameters[2] = 1;
        outer.parameters[3] = 1;
        auto inner = outer;
        inner.flags = KHAOZ_CANVAS_SHADOW_INSIDE;
        const std::array rows{outer, inner};

        plan display;
        display.read({rows});
        const auto items = display.instances();
        REQUIRE(items.size() == 2);
        CHECK(items[0].geometry == vector{1, -1, 17, 16});
        CHECK(items[1].geometry == vector{4, 5, 10, 12});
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
