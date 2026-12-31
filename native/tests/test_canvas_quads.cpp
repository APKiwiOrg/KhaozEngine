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
    std::ranges::fill(box.radii, 5.0F);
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
    const auto edge =
        std::ranges::find_if(display.quads(), [](const quad& piece) { return covers(piece, 12.5F, 2.5F); });
    REQUIRE(edge != display.quads().end());
    CHECK(edge->kind == quad_kind::color);
    CHECK(edge->data == vector{0, 0, 0.75F, 0.75F});
}

TEST_CASE("The knockout shadow omits its guaranteed empty center and keeps its edges") {
    auto shadow = rectangle(KHAOZ_CANVAS_SHADOW, {8, 10, 40, 25});
    shadow.flags = KHAOZ_CANVAS_SHADOW_KNOCKOUT;
    std::ranges::fill(shadow.radii, 3.0F);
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
    CHECK(paints(8.5F, 22.5F));
}

constexpr std::array copy_pictures{khaoz_canvas_picture{7, KHAOZ_CANVAS_POINT, 0}};
constexpr std::array copy_extents{khaoz::gpu::texture_sampling_extent{64u | (64u << 15u)}};

khaoz_canvas_row atlas_picture() {
    auto picture = rectangle(KHAOZ_CANVAS_PICTURE, {8, 12, 12, 9});
    std::ranges::fill(picture.color, 1.0F);
    picture.flags = KHAOZ_CANVAS_PICTURE_PREMULTIPLIED;
    picture.data = 1;
    const vector uv{14.0F / 64, 5.0F / 64, 12.0F / 64, 9.0F / 64};
    std::ranges::copy(uv, picture.parameters);
    return picture;
}

TEST_CASE("A whole device pixel names the corresponding base-mip atlas texel") {
    const std::array rows{atlas_picture()};
    plan display;
    display.read({.rows = rows, .pictures = copy_pictures, .extents = copy_extents});
    REQUIRE(display.quads().size() == 1);
    const auto& picture = display.quads().front();
    CHECK(picture.kind == quad_kind::copy);
    CHECK(picture.bounds == vector{8, 12, 20, 21});
    CHECK(picture.data[0] == 6);
    CHECK(picture.data[1] == -7);
}

TEST_CASE("Magnification keeps the source sampler") {
    auto picture = atlas_picture();
    picture.bounds[2] = 18;
    const std::array rows{picture};
    plan display;
    display.read({.rows = rows, .pictures = copy_pictures, .extents = copy_extents});
    REQUIRE(display.quads().size() == 1);
    CHECK(display.quads().front().kind == quad_kind::picture_sample);
}

TEST_CASE("Opacity and additive paint cannot return an unchanged texel") {
    auto tint = atlas_picture();
    tint.color[3] = 0.4F;
    auto light = atlas_picture();
    light.flags |= KHAOZ_CANVAS_ADDITIVE;
    auto grey = atlas_picture();
    grey.flags |= KHAOZ_CANVAS_PICTURE_PAINT;
    grey.extra[10] = 0.25F;
    const std::array rows{tint, light, grey};
    plan display;
    display.read({.rows = rows, .pictures = copy_pictures, .extents = copy_extents});
    REQUIRE(display.quads().size() == 3);
    CHECK(display.quads()[0].kind == quad_kind::copy_tint);
    CHECK(display.quads()[1].kind == quad_kind::copy_tint);
    CHECK(display.quads()[2].kind == quad_kind::picture_sample);
}

TEST_CASE("Texel copies cover a repeated frame with an incomplete last tile") {
    auto frame = atlas_picture();
    frame.kind = KHAOZ_CANVAS_FRAME;
    frame.flags |= KHAOZ_CANVAS_REPEAT_CENTER;
    frame.bounds[2] = 29;
    frame.parameters[2] = 8.0F / 64;
    frame.extra[0] = frame.extra[2] = 0.25F;
    frame.extra[4] = frame.extra[6] = 2;
    frame.extra[8] = 4;

    SUBCASE("few tiles") { frame.bounds[2] = 29; }
    SUBCASE("many tiles") { frame.bounds[2] = 93; }

    const std::array rows{frame};
    plan display;
    display.read({.rows = rows, .pictures = copy_pictures, .extents = copy_extents});
    check_partition(display.quads(), {8, 12, 8 + frame.bounds[2], 21});
    REQUIRE(std::ranges::all_of(display.quads(), [](const quad& piece) { return piece.kind == quad_kind::copy; }));

    const float pixel = frame.bounds[2] + 5.5F;
    const auto last =
        std::ranges::find_if(display.quads(), [&](const quad& piece) { return covers(piece, pixel, 13.5F); });
    REQUIRE(last != display.quads().end());
    const int offset = static_cast<int>(pixel - last->data[0]);
    const int period = static_cast<int>(last->part & 32767u);
    const int texel = period == 0 ? static_cast<int>(pixel) + static_cast<int>(last->data[0])
                                  : static_cast<int>(last->data[2]) + offset % period;
    CHECK(texel == 16);
}

TEST_SUITE_END();

} // namespace
