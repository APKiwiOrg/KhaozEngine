#include "render/canvas/canvas_plan.hpp"
#include "render/canvas/canvas_projection.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <limits>
#include <memory>
#include <utility>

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
    TEST_CASE("A containing rectangular clip leaves a plain row eligible for direct drawing") {
        auto rectangle = box({0, 0, 6, 6});
        rectangle.kind = KHAOZ_CANVAS_CLIP_BEGIN;
        auto rounded = rectangle;
        rounded.radii[0] = 3;
        auto end = khaoz_canvas_row{};
        end.kind = KHAOZ_CANVAS_CLIP_END;
        const auto contained = box({1, 1, 4, 4});
        const auto crossing = box({5, 5, 2, 2});
        const std::array rows{rectangle, contained, crossing, end, rounded, contained, end};

        plan display;
        display.read({rows});

        const auto items = display.instances();
        REQUIRE(items.size() == 3);
        CHECK(items[0].scope_meta[0] == 0);
        CHECK(items[0].scope_meta[1] != 0);
        CHECK(items[1].scope_meta[0] != 0);
        CHECK(items[1].scope_meta[1] == 0);
        CHECK(items[2].scope_meta[0] != 0);
        CHECK(items[2].scope_meta[1] == 0);
    }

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

    TEST_CASE("Picture paint uses a same-texture mix and keeps ordinary pictures plain") {
        auto plain = box({1, 2, 3, 4}, {1, 1, 1, 1});
        plain.kind = KHAOZ_CANVAS_PICTURE;
        plain.data = 1;
        auto painted = plain;
        painted.flags = KHAOZ_CANVAS_PICTURE_PAINT;
        painted.fill = 1;
        painted.extra[10] = 1.0F;
        painted.extra[11] = -1.0F;
        khaoz_canvas_fill mix{};
        mix.kind = KHAOZ_CANVAS_FILL_PICTURE_MIX;
        mix.geometry[0] = 0.5F;
        mix.geometry[2] = 0.5F;
        mix.geometry[3] = 1.0F;
        mix.tile[0] = 0.25F;
        std::array rows{plain, painted};
        const std::array fills{mix};
        const std::array pictures{khaoz_canvas_picture{7, KHAOZ_CANVAS_POINT, 0}};

        plan display;
        display.read({rows, fills, pictures});
        REQUIRE(display.instances().size() == 2);
        CHECK(display.instances()[0].scope_meta[1] != 0);
        CHECK(display.instances()[1].scope_meta[1] == 0);
        REQUIRE(display.runs().size() == 1);
        CHECK(display.runs()[0].count == rows.size());

        rows[1].extra[10] = -0.25F;
        try {
            display.read({rows, fills, pictures});
            FAIL_CHECK("picture greyscale accepted a negative share");
        } catch (const input_failure& failure) {
            CHECK(failure.reason == KHAOZ_CANVAS_REASON_RANGE);
            CHECK(failure.row == 1);
        }

        for (const uint32_t slot : {10u, 11u}) {
            CAPTURE(slot);
            rows[1] = painted;
            rows[1].extra[slot] = 1.25F;
            try {
                display.read({rows, fills, pictures});
                FAIL_CHECK("Picture paint accepted an out-of-range effect");
            } catch (const input_failure& failure) {
                CHECK(failure.reason == KHAOZ_CANVAS_REASON_RANGE);
                CHECK(failure.row == 1);
            }
        }

        auto with_stop = mix;
        with_stop.stop_count = 1;
        auto with_picture = mix;
        with_picture.picture = 1;
        auto with_share = mix;
        with_share.tile[0] = 1.25F;
        auto negative_share = mix;
        negative_share.tile[0] = -0.25F;
        rows[1] = painted;
        rows[1].extra[11] = -1.25F;
        try {
            display.read({rows, fills, pictures});
            FAIL_CHECK("Picture paint accepted brightness below minus one");
        } catch (const input_failure& failure) {
            CHECK(failure.reason == KHAOZ_CANVAS_REASON_RANGE);
            CHECK(failure.row == 1);
        }
        auto gradient = mix;
        gradient.kind = KHAOZ_CANVAS_FILL_LINEAR;
        gradient.stop_count = 1;
        auto mixed_box = box({1, 2, 3, 4});
        mixed_box.fill = 1;
        for (const auto& [row, fill] :
             {std::pair{painted, with_stop}, std::pair{painted, with_picture}, std::pair{painted, with_share},
              std::pair{painted, gradient}, std::pair{painted, negative_share}, std::pair{mixed_box, mix}}) {
            CAPTURE(row.kind);
            CAPTURE(fill.kind);
            CAPTURE(fill.stop_count);
            CAPTURE(fill.picture);
            CAPTURE(fill.tile[0]);
            rows[1] = row;
            const std::array rejected{fill};
            try {
                display.read({rows, rejected, pictures});
                FAIL_CHECK("An incompatible picture paint fill was accepted");
            } catch (const input_failure& failure) {
                CHECK(failure.reason == KHAOZ_CANVAS_REASON_FILL);
                CHECK(failure.row == 1);
            }
        }
    }

    TEST_CASE("A projection is reused only within one recording and target extent") {
        projection_cache projection;
        const auto first = std::make_shared<int>(0);
        const auto second = std::make_shared<int>(0);
        const layer_size host{800, 600};
        const layer_size offscreen{128, 64};
        CHECK_FALSE(projection.matches(host, first));
        projection.written(host, first);
        CHECK(projection.matches(host, first));
        CHECK_FALSE(projection.matches(offscreen, first));
        CHECK_FALSE(projection.matches({host.width, 512}, first));
        CHECK_FALSE(projection.matches(host, second));
        projection.written(offscreen, first);
        CHECK_FALSE(projection.matches(host, first));
        CHECK(projection.matches(offscreen, first));
    }

    TEST_CASE("A box color mix preserves its share and refuses values outside one") {
        auto mixed = box({1, 2, 3, 4}, {1, 0, 0, 1});
        mixed.flags = KHAOZ_CANVAS_BOX_MIX;
        mixed.extra[6] = 1.0F;
        mixed.extra[7] = 1.0F;
        constexpr float share = 0.25F;
        mixed.parameters[1] = share;

        plan display;
        const std::array accepted{mixed};
        display.read({accepted});
        REQUIRE(display.instances().size() == 1);
        CHECK(display.instances().front().parameters[2] == share);

        for (const float invalid : {-0.25F, 1.25F}) {
            CAPTURE(invalid);
            mixed.parameters[1] = invalid;
            const std::array refused{mixed};
            try {
                display.read({refused});
                FAIL_CHECK("A box color mix accepted a share outside its range");
            } catch (const input_failure& failure) {
                CHECK(failure.reason == KHAOZ_CANVAS_REASON_RANGE);
                CHECK(failure.row == 0);
            }
        }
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
        border.parameters[0] = 0.0001F;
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

    TEST_CASE("A collapsed group validates its rows and keeps the following drawing visible") {
        for (const auto kind : {KHAOZ_CANVAS_TRANSFORM_BEGIN, KHAOZ_CANVAS_LAYER_BEGIN}) {
            for (const float scale : {0.0F, 0.0001F}) {
                auto group = box({0, 0, 5, 5});
                group.kind = kind;
                group.parameters[0] = 0.5F;
                group.extra[0] = group.extra[5] = scale;
                group.extra[2] = 1500;
                khaoz_canvas_row end{};
                end.kind = kind == KHAOZ_CANVAS_LAYER_BEGIN ? KHAOZ_CANVAS_LAYER_END : KHAOZ_CANVAS_TRANSFORM_END;
                const auto hidden = box({0, 0, 2, 2}, {1, 0, 0, 1});
                const auto visible = box({1, 1, 2, 2}, {0, 1, 0, 1});
                std::array rows{group, hidden, end, visible};

                plan display;
                display.read({rows});
                REQUIRE(display.instances().size() == 1);
                CHECK(display.instances()[0].color == vector{0, 1, 0, 1});

                rows[1].bounds[2] = -1;
                try {
                    display.read({rows});
                    FAIL_CHECK("The invisible box was accepted with a negative width");
                } catch (const input_failure& failure) {
                    CHECK(failure.reason == KHAOZ_CANVAS_REASON_NEGATIVE_SIZE);
                    CHECK(failure.row == 1);
                }
            }
        }
    }

    TEST_CASE("A narrow frame preserves the ratio of its opposing margins") {
        auto frame = box({0, 0, 12, 6});
        frame.kind = KHAOZ_CANVAS_FRAME;
        frame.extra[4] = frame.extra[6] = 8;
        frame.extra[5] = 4;
        frame.extra[7] = 8;
        instance prepared{};
        REQUIRE(make_primitive(frame, 0, prepared));
        CHECK(prepared.extra[1] == vector{6, 2, 6, 4});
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

    TEST_CASE("Isolated nested layers are encoded inner first and cropped to the visible pixels") {
        auto outer = box({1, 1, 14, 14});
        outer.kind = KHAOZ_CANVAS_LAYER_BEGIN;
        outer.parameters[0] = 0.5F;
        outer.extra[0] = 1;
        outer.extra[5] = 1;

        auto inner = outer;
        inner.bounds[0] = 4;
        inner.bounds[1] = 3;
        khaoz_canvas_row end{};
        end.kind = KHAOZ_CANVAS_LAYER_END;

        const std::array rows{outer, inner, box({4, 3, 4, 4}, {1, 0, 0, 1}), end, end};
        plan display;
        display.read({.rows = rows, .output = {10, 9}});
        const auto execution = display.execution();
        REQUIRE(execution.size() == 3);
        const auto targets = display.targets();
        REQUIRE(targets.size() == 3);
        CHECK(execution[0] == 2);
        CHECK(execution[1] == 1);
        CHECK(execution[2] == 0);
        CHECK(targets[0].size == layer_size{10, 9});
        CHECK(targets[1].size == layer_size{10, 9});
        CHECK(targets[2].size == layer_size{6, 7});
        const auto batches = display.runs();
        REQUIRE(batches.size() == 3);
        CHECK(batches[0].image.layer == 0);
        CHECK(batches[1].image.layer == 2);
        CHECK(batches[2].image.layer == 1);
    }

    TEST_CASE("An unturned layer keeps physical pixel spacing through a fractional crop") {
        const layer_region region{.bounds = {0.5F, 1, 4.5F, 4}, .available = {0, 0, 20, 20}};
        const transform scaled{{1.25F, 0, 0.5F, 0}, {0, 1.25F, 0.25F, 0}};
        const auto layout = crop_layer(region, scaled, 64);

        if (!layout) {
            FAIL("Expected a visible layer layout");
            return;
        }
        CHECK(layout->crop == vector{0, 0, 7, 6});
        CHECK(layout->size == layer_size{7, 6});
        CHECK(layout->content.apply({0.5F, 1}) == point{1.125F, 1.5F});
        CHECK(layout->content.apply({1.5F, 2}) == point{2.375F, 2.75F});
    }

    TEST_CASE("Layer formats preserve host alpha and provide an alpha-bearing fallback") {
        using enum khaoz::render::gfx::pixel_format;
        CHECK(layer_format(rgba8_unorm) == rgba8_unorm);
        CHECK(layer_format(bgra8_unorm) == bgra8_unorm);
        CHECK(layer_format(rgba32_float) == rgba32_float);
        CHECK(layer_format(r8_unorm) == rgba8_unorm);
        CHECK(layer_format(r32_float) == rgba16_float);
        CHECK(layer_format(rg16_float) == rgba16_float);
    }

    TEST_CASE("An unmasked, fully opaque layer that only moves draws into its parent") {
        auto begin = box({0, 0, 6, 6});
        begin.kind = KHAOZ_CANVAS_LAYER_BEGIN;
        begin.parameters[0] = 1;
        begin.extra[0] = 1;
        begin.extra[2] = 2;
        begin.extra[5] = 1;
        khaoz_canvas_row end{};
        end.kind = KHAOZ_CANVAS_LAYER_END;
        const std::array rows{begin, box({0, 0, 3, 3}), end};

        plan display;
        display.read({.rows = rows, .output = {9, 9}});
        const auto execution = display.execution();
        REQUIRE(execution.size() == 1);
        CHECK(execution.front() == 0);
        const auto items = display.instances();
        REQUIRE(items.size() == 1);
        CHECK(items.front().geometry == vector{2, 0, 5, 3});
    }

    TEST_CASE("Bad table references and excessive nesting identify the first refused row") {
        auto image = box({0, 0, 1, 1});
        image.kind = KHAOZ_CANVAS_PICTURE;
        image.data = 1;
        const std::array pictures{khaoz_canvas_picture{7, KHAOZ_CANVAS_POINT, 0}};
        const auto good = box({0, 0, 1, 1});
        const std::array valid{good, image};
        plan display;
        display.read({valid, {}, pictures});
        REQUIRE(display.instances().size() == 2);

        image.data = 2;
        const std::array invalid{good, image};
        try {
            display.read({invalid, {}, pictures});
            FAIL_CHECK("An absent picture row was accepted");
        } catch (const input_failure& failure) {
            CHECK(failure.reason == KHAOZ_CANVAS_REASON_TABLE);
            CHECK(failure.row == 1);
        }

        auto clip = good;
        clip.kind = KHAOZ_CANVAS_CLIP_BEGIN;
        std::array<khaoz_canvas_row, 2 * size_t{KHAOZ_CANVAS_MAX_NESTING}> maximum{};
        const auto clips = std::span{maximum};
        std::ranges::fill(clips.first<KHAOZ_CANVAS_MAX_NESTING>(), clip);
        auto end = khaoz_canvas_row{};
        end.kind = KHAOZ_CANVAS_CLIP_END;
        std::ranges::fill(clips.last<KHAOZ_CANVAS_MAX_NESTING>(), end);
        display.read({maximum});
        maximum[KHAOZ_CANVAS_MAX_NESTING] = clip;
        try {
            display.read({maximum});
            FAIL_CHECK("A deeper canvas scope was accepted");
        } catch (const input_failure& failure) {
            CHECK(failure.reason == KHAOZ_CANVAS_REASON_NESTING);
            CHECK(failure.row == KHAOZ_CANVAS_MAX_NESTING);
        }

        const std::array surplus{end};
        try {
            display.read({surplus});
            FAIL_CHECK("A surplus clip end was accepted");
        } catch (const input_failure& failure) {
            CHECK(failure.reason == KHAOZ_CANVAS_REASON_SCOPE);
            CHECK(failure.row == 0);
        }
    }

    TEST_CASE("A refused row identifies its first bad field category and source row") {
        const auto good = box({1, 2, 3, 4});
        const auto infinity = std::numeric_limits<float>::infinity();
        auto flagged = good;
        flagged.flags = 4;
        auto layer = good;
        layer.kind = KHAOZ_CANVAS_LAYER_BEGIN;
        layer.parameters[0] = 2;
        auto frame = good;
        frame.kind = KHAOZ_CANVAS_FRAME;
        frame.data = 1;
        frame.extra[0] = -1;
        auto picture = good;
        picture.kind = KHAOZ_CANVAS_PICTURE;
        picture.data = 1;
        const std::array pictures{khaoz_canvas_picture{7, 2, 0}};
        const std::array valid_pictures{khaoz_canvas_picture{7, KHAOZ_CANVAS_POINT, 0}};
        auto painted = good;
        painted.fill = 1;
        khaoz_canvas_fill fill{};
        fill.kind = KHAOZ_CANVAS_FILL_RADIAL;
        fill.stop_count = 1;
        const std::array fills{fill};
        khaoz_canvas_row scaled{};
        scaled.kind = KHAOZ_CANVAS_TRANSFORM_BEGIN;
        scaled.extra[0] = scaled.extra[5] = 2;
        auto overgrown = scaled;
        overgrown.extra[0] = coordinate_limit;
        struct refusal_case {
            khaoz_canvas_row row;
            khaoz_canvas_reason reason;
            std::span<const khaoz_canvas_picture> pictures{};
            std::span<const khaoz_canvas_fill> fills{};
        };
        const std::array cases{refusal_case{{}, KHAOZ_CANVAS_REASON_KIND},
                               refusal_case{box({1, infinity, 3, 4}), KHAOZ_CANVAS_REASON_NONFINITE},
                               refusal_case{box({1, 2, -3, 4}), KHAOZ_CANVAS_REASON_NEGATIVE_SIZE},
                               refusal_case{box({2 * coordinate_limit, 2, 3, 4}), KHAOZ_CANVAS_REASON_RANGE},
                               refusal_case{flagged, KHAOZ_CANVAS_REASON_FLAGS},
                               refusal_case{layer, KHAOZ_CANVAS_REASON_OPACITY},
                               refusal_case{frame, KHAOZ_CANVAS_REASON_MARGIN, valid_pictures},
                               refusal_case{picture, KHAOZ_CANVAS_REASON_SAMPLER, pictures},
                               refusal_case{painted, KHAOZ_CANVAS_REASON_FILL, {}, fills},
                               refusal_case{overgrown, KHAOZ_CANVAS_REASON_TRANSFORM}};
        plan display;
        const std::array passing{good, good};
        display.read({passing});
        REQUIRE(display.instances().size() == 2);
        for (const auto& item : cases) {
            CAPTURE(item.reason);
            try {
                const std::array failing{item.reason == KHAOZ_CANVAS_REASON_TRANSFORM ? scaled : good, item.row};
                display.read({failing, item.fills, item.pictures});
                FAIL_CHECK("Invalid canvas input was accepted");
            } catch (const input_failure& failure) {
                CHECK(failure.row == 1);
                CHECK(failure.reason == item.reason);
            }
        }
    }
}
