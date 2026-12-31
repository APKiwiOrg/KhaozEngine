#include "render/canvas/canvas_plan.hpp"

#include <doctest/doctest.h>

#include <algorithm>

namespace {
using namespace khaoz::render::canvas;

khaoz_canvas_row rectangle(uint32_t kind, const vector& bounds) {
    khaoz_canvas_row row{};
    row.kind = kind;
    std::ranges::copy(bounds, row.bounds);
    row.color[3] = 0.5F;
    return row;
}

bool covers(const quad& q, float x, float y) {
    return q.bounds[0] <= x && x < q.bounds[2] && q.bounds[1] <= y && y < q.bounds[3];
}

void check_partition(std::span<const quad> quads, const vector& expected) {
    for (const auto& piece : quads) {
        CHECK(piece.bounds[0] >= expected[0]);
        CHECK(piece.bounds[1] >= expected[1]);
        CHECK(piece.bounds[2] <= expected[2]);
        CHECK(piece.bounds[3] <= expected[3]);
    }
    const int right = static_cast<int>(expected[2]);
    const int bottom = static_cast<int>(expected[3]);
    for (int y = static_cast<int>(expected[1]); y < bottom; ++y)
        for (int x = static_cast<int>(expected[0]); x < right; ++x)
            REQUIRE(std::ranges::count_if(quads, [&](const quad& q) {
                        return covers(q, static_cast<float>(x) + 0.5F, static_cast<float>(y) + 0.5F);
                    }) == 1);
}

constexpr std::array pictures{khaoz_canvas_picture{7, KHAOZ_CANVAS_LINEAR, 0}};

khaoz_canvas_row edged_frame() {
    auto row = rectangle(KHAOZ_CANVAS_FRAME, {2, 3, 32, 24});
    row.data = 1;
    row.parameters[2] = row.parameters[3] = 1;
    std::ranges::fill(std::span{row.extra}.first<4>(), 0.25F);
    std::ranges::fill(std::span{row.extra}.subspan<4, 4>(), 3.5F);
    return row;
}

TEST_SUITE_BEGIN("CanvasQuads");
TEST_CASE("Frame tiles retain one owner at a fractional seam through a nested clip") {
    auto frame = edged_frame();
    frame.flags = KHAOZ_CANVAS_REPEAT_CENTER;
    frame.extra[8] = 9;
    const auto outer = rectangle(KHAOZ_CANVAS_CLIP_BEGIN, {1, 4, 29, 20});
    const auto inner = rectangle(KHAOZ_CANVAS_CLIP_BEGIN, {3, 2, 28, 24});
    const auto end = rectangle(KHAOZ_CANVAS_CLIP_END, {});
    const std::array rows{outer, inner, frame, end, end};
    plan display;
    display.read({rows, {}, pictures});
    REQUIRE(display.instances().size() == 1);
    REQUIRE(display.runs().size() == 1);
    CHECK(std::ranges::any_of(display.quads(), [](const quad& piece) { return piece.kind == quad_kind::frame; }));
    const vector visible{3, 4, 30, 24};
    check_partition(display.quads(), visible);

    display.read({rows, {}, pictures}, quad_mode::whole);
    REQUIRE(display.quads().size() == 1);
    CHECK(display.quads().front().kind == quad_kind::exact);
    CHECK(display.quads().front().bounds == visible);
}

TEST_CASE("A long repeat samples its center without one quad per tile") {
    auto frame = edged_frame();
    frame.flags = KHAOZ_CANVAS_REPEAT_CENTER;
    frame.extra[8] = 0.25F;
    const std::array rows{frame};
    plan display;
    display.read({rows, {}, pictures});
    CHECK(std::ranges::count_if(display.quads(),
                                [](const quad& piece) { return piece.kind == quad_kind::frame_sample; }) == 1);
    check_partition(display.quads(), {2, 3, 34, 27});
}

TEST_CASE("The short fill stays inside the inner edge of a rounded translucent border") {
    auto box = rectangle(KHAOZ_CANVAS_BOX, {1, 2, 26, 16});
    std::ranges::fill(box.radii, 5);
    box.parameters[0] = 2;
    box.color[0] = 1;
    box.extra[2] = 1;
    box.extra[3] = 0.75F;
    const std::array rows{box};
    plan display;
    display.read({rows});
    check_partition(display.quads(), {1, 2, 27, 18});
    const auto fill = std::ranges::find_if(
        display.quads(), [](const quad& piece) { return piece.kind == quad_kind::color && piece.data[0] > 0; });
    REQUIRE(fill != display.quads().end());
    CHECK(fill->bounds[0] >= 3);
    CHECK(fill->bounds[1] >= 4);
    CHECK(fill->bounds[2] <= 25);
    CHECK(fill->bounds[3] <= 16);
    CHECK(covers(*fill, 12.5F, 9.5F));
}

TEST_CASE("The knockout shadow omits its guaranteed empty center and keeps its edges") {
    auto shadow = rectangle(KHAOZ_CANVAS_SHADOW, {8, 10, 40, 25});
    shadow.flags = KHAOZ_CANVAS_SHADOW_KNOCKOUT;
    std::ranges::fill(shadow.radii, 3);
    shadow.parameters[3] = 2;
    const std::array rows{shadow};
    plan display;
    display.read({rows});
    const auto paints = [&](float x, float y) {
        return std::ranges::any_of(display.quads(), [&](const quad& piece) { return covers(piece, x, y); });
    };
    CHECK_FALSE(paints(19.5F, 22.5F));
    CHECK(paints(11.5F, 8.5F));
    CHECK(paints(27.5F, 35.5F));
    CHECK(std::ranges::any_of(display.quads(), [](const quad& piece) { return piece.kind == quad_kind::shadow_y; }));
}

TEST_SUITE_END();

} // namespace
