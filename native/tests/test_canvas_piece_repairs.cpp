#include "render/canvas/canvas_plan.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <vector>

namespace {
using namespace khaoz::render::canvas;

constexpr std::array point_atlas{khaoz_canvas_picture{7, KHAOZ_CANVAS_POINT, 0}};
constexpr std::array linear_atlas{khaoz_canvas_picture{7, KHAOZ_CANVAS_LINEAR, 0}};
constexpr std::array texture_extents{khaoz::gpu::texture_sampling_extent{32u | (8u << 15u)}};

khaoz_canvas_row row(uint32_t kind, const vector& bounds) {
    khaoz_canvas_row value{};
    value.kind = kind;
    std::ranges::copy(bounds, value.bounds);
    std::ranges::fill(value.color, 1.0F);
    return value;
}

khaoz_canvas_row frame(const vector& bounds) {
    auto value = row(KHAOZ_CANVAS_FRAME, bounds);
    value.flags = static_cast<uint32_t>(KHAOZ_CANVAS_PICTURE_PREMULTIPLIED) |
                  static_cast<uint32_t>(KHAOZ_CANVAS_REPEAT_CENTER) | static_cast<uint32_t>(KHAOZ_CANVAS_SNAP);
    value.data = 1;
    value.parameters[2] = value.parameters[3] = 1;
    return value;
}

TEST_SUITE_BEGIN("CanvasPieceRepairs");

TEST_CASE("A frame copy certifies the repeat drift across the whole edge") {
    struct example {
        float scale;
        float tile;
        bool copies;
    };
    for (const auto& [scale, tile, copies] :
         std::array{example{1.333F, 24, false}, example{1.1F, 29.095F, false}, example{1, 32.01F, false},
                    example{1, 32, true}, example{4.0F / 3, 24, true}}) {
        CAPTURE(scale);
        CAPTURE(tile);
        auto begin = row(KHAOZ_CANVAS_TRANSFORM_BEGIN, {});
        begin.extra[0] = begin.extra[5] = scale;
        auto repeated = frame({0, 0, 3840 / scale, 8 / scale});
        repeated.extra[8] = tile;
        const std::array rows{begin, repeated, row(KHAOZ_CANVAS_TRANSFORM_END, {})};
        plan display;
        display.read({.rows = rows, .pictures = point_atlas, .extents = texture_extents});
        REQUIRE_FALSE(display.quads().empty());
        const auto wants_copy = [](const quad& piece) { return piece.kind == quad_kind::copy; };
        CHECK(std::ranges::any_of(display.quads(), wants_copy) == copies);
        if (!copies)
            CHECK(
                std::ranges::any_of(display.quads(), [](const quad& p) { return p.kind == quad_kind::frame_sample; }));
    }
}

TEST_CASE("A repeat too small to advance its first edge keeps the sampled middle") {
    auto tiny_step = frame({0, 0, 128, 72});
    tiny_step.extra[0] = tiny_step.extra[2] = 0.25F;
    tiny_step.extra[4] = tiny_step.extra[6] = 24;
    tiny_step.extra[8] = 0.0000001F;
    plan display;
    const std::array rows{tiny_step};
    display.read({.rows = rows, .pictures = linear_atlas});
    const auto middle = std::ranges::find_if(display.quads(), [](const quad& piece) {
        return piece.bounds[0] <= 64 && piece.bounds[2] > 64 && piece.bounds[1] <= 30 && piece.bounds[3] > 30;
    });
    REQUIRE(middle != display.quads().end());
    CHECK(middle->kind == quad_kind::frame_sample);
}

TEST_CASE("Subpixel frames and small rounded boxes stay at one quad per row") {
    auto fractional = frame({0.25F, 0.25F, 0.5F, 0.5F});
    fractional.flags &= ~static_cast<uint32_t>(KHAOZ_CANVAS_SNAP);
    const std::vector rows(KHAOZ_CANVAS_MAX_ROWS, fractional);
    auto small_box = row(KHAOZ_CANVAS_BOX, {2, 2, 8, 8});
    std::ranges::fill(small_box.radii, 2.0F);
    small_box.parameters[0] = 1;
    const std::array boxes{small_box};
    plan display;
    display.read({.rows = rows, .pictures = point_atlas, .extents = texture_extents});
    CHECK(display.quads().size() == rows.size());
    display.read({.rows = boxes});
    REQUIRE(display.quads().size() == 1);
    CHECK(display.quads().front().kind == quad_kind::exact);
}

TEST_CASE("The exact and compact programs preserve incompatible pieces") {
    const std::array fractional{row(KHAOZ_CANVAS_BOX, {0.25F, 0, 48, 42})};
    plan display;
    display.read({.rows = fractional});
    REQUIRE(display.runs().size() == 1);
    CHECK(display.runs().front().short_path);
    CHECK_FALSE(display.runs().front().compact_path);
    display.read({.rows = fractional}, quad_mode::whole);
    REQUIRE(display.quads().size() == 1);
    CHECK(display.quads().front().kind == quad_kind::exact);
    CHECK_FALSE(display.runs().front().short_path);
}

TEST_CASE("An additive short box paints RGB without taking away destination coverage") {
    auto additive = row(KHAOZ_CANVAS_BOX, {2, 2, 46, 42});
    additive.flags = KHAOZ_CANVAS_ADDITIVE;
    additive.color[3] = 0.5F;
    std::ranges::fill(additive.radii, 4.0F);
    const std::array rows{additive};
    plan display;
    display.read({.rows = rows});
    const auto middle = std::ranges::find_if(display.quads(), [](const quad& p) { return p.kind == quad_kind::color; });
    REQUIRE(middle != display.quads().end());
    CHECK(middle->data == vector{0.5F, 0.5F, 0.5F, 0});
}

TEST_CASE("The short gradient stays inside its two stops") {
    auto box = row(KHAOZ_CANVAS_BOX, {0, 0, 60, 60});
    box.fill = 1;
    khaoz_canvas_fill fill{};
    fill.kind = KHAOZ_CANVAS_FILL_LINEAR;
    fill.stop_count = 2;
    fill.geometry[0] = 10;
    fill.geometry[2] = 15;
    fill.offsets[0] = 0.2F;
    fill.offsets[1] = 0.8F;
    const std::array rows{box};
    const std::array fills{fill};
    plan display;
    display.read({.rows = rows, .fills = fills});
    REQUIRE(display.quads().size() == 1);
    CHECK(display.quads().front().kind == quad_kind::exact);
}

TEST_CASE("A sampled frame uses its trailing margins for its trailing piece") {
    auto picture = frame({0, 0, 100, 90});
    picture.flags = 0;
    picture.extra[0] = picture.extra[1] = picture.extra[2] = picture.extra[3] = 0.2F;
    picture.extra[4] = 8;
    picture.extra[5] = 9;
    picture.extra[6] = 13;
    picture.extra[7] = 16;
    const std::array rows{picture};
    plan display;
    display.read({.rows = rows, .pictures = linear_atlas});
    const auto trailing = std::ranges::find_if(display.quads(), [](const quad& p) { return p.part == 10u; });
    REQUIRE(trailing != display.quads().end());
    CHECK(trailing->data[2] == 13);
    CHECK(trailing->data[3] == 16);
}

TEST_CASE("Nested rounded clips limit a large box's short middle to both interiors") {
    auto first = row(KHAOZ_CANVAS_CLIP_BEGIN, {0, 0, 80, 80});
    std::ranges::fill(first.radii, 16.0F);
    const auto second = row(KHAOZ_CANVAS_CLIP_BEGIN, {2, 4, 76, 72});
    const auto end = row(KHAOZ_CANVAS_CLIP_END, {});
    const std::array rows{first, second, row(KHAOZ_CANVAS_BOX, {0, 0, 80, 80}), end, end};
    plan display;
    display.read({rows});
    const auto fast = std::ranges::find_if(display.quads(), [](const quad& p) { return p.kind == quad_kind::color; });
    REQUIRE(fast != display.quads().end());
    CHECK(fast->bounds == vector{3, 17, 77, 63});
}

TEST_CASE("Long frame copies retain distinct repeat periods on both axes") {
    auto picture = frame({0, 0, 140, 130});
    picture.parameters[2] = 2.0F / 32;
    picture.parameters[3] = 3.0F / 8;
    picture.extra[8] = 2;
    picture.extra[9] = 3;
    const std::array rows{picture};
    plan display;
    display.read({.rows = rows, .pictures = point_atlas, .extents = texture_extents});
    REQUIRE(display.quads().size() == 1);
    CHECK(display.quads().front().kind == quad_kind::copy);
    CHECK(display.quads().front().part == (2u | (3u << 15u)));
}

TEST_SUITE_END();

} // namespace
