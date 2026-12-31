#include "canvas_test_page.hpp"
#include "text_test_font.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <set>
#include <string>
#include <tuple>
#include <vector>

namespace {

using namespace khaoz::render::canvas;
using khaoz::test::canvas::page;
using khaoz::test::canvas::refused;
using khaoz::test::text::open_font;
using khaoz::test::text::shipped_file;

auto fields(const instance& item) {
    return std::tie(item.bounds, item.geometry, item.radii, item.color, item.parameters, item.extra, item.meta,
                    item.mapping.x, item.mapping.y, item.inverse.x, item.inverse.y, item.scope_meta);
}

// What a call hands to the graphics card.
struct drawing {
    std::vector<instance> items;
    std::vector<run> runs;
    std::vector<pass> targets;

    bool operator==(const drawing& other) const {
        return std::ranges::equal(
                   items, other.items,
                   [](const instance& left, const instance& right) { return fields(left) == fields(right); }) &&
               std::ranges::equal(runs, other.runs,
                                  [](const run& left, const run& right) {
                                      return left.image == right.image && left.count == right.count &&
                                             left.first_instance == right.first_instance;
                                  }) &&
               std::ranges::equal(targets, other.targets, {}, &pass::size, &pass::size);
    }
};

drawing read(plan& display, const page& input) {
    display.read(input.list());
    const auto items = display.instances();
    const auto runs = display.runs();
    const auto targets = display.targets();
    return {{items.begin(), items.end()}, {runs.begin(), runs.end()}, {targets.begin(), targets.end()}};
}

// Scales about the middle of the bounds.
transform growth(const vector& bounds, float scale) {
    const float x = bounds[0] + bounds[2] / 2;
    const float y = bounds[1] + bounds[3] / 2;
    return {{scale, 0, x - x * scale, 0}, {0, scale, y - y * scale, 0}};
}

struct spin {
    float degrees;
    float scale;
};

transform turn(const spin& by) {
    const float angle = by.degrees * 3.14159265F / 180;
    const float scale = by.scale;
    return {{scale * std::cos(angle), -scale * std::sin(angle), 60, 0},
            {scale * std::sin(angle), scale * std::cos(angle), 10, 0}};
}

struct look {
    uint32_t flags;
    float opacity{1};
};

void open_layer(page& input, const vector& bounds, const transform& motion, const look& of) {
    auto& row = input.add(KHAOZ_CANVAS_LAYER_BEGIN);
    row.flags = of.flags;
    row.parameters[0] = of.opacity;
    std::ranges::copy(bounds, row.bounds);
    std::ranges::copy(motion.x, row.extra);
    std::ranges::copy(motion.y, row.extra + 4);
}

void open_transform(page& input, const transform& motion) {
    auto& row = input.add(KHAOZ_CANVAS_TRANSFORM_BEGIN);
    std::ranges::copy(motion.x, row.extra);
    std::ranges::copy(motion.y, row.extra + 4);
}

void add_box(page& input, const vector& bounds) {
    auto& row = input.add(KHAOZ_CANVAS_BOX);
    std::ranges::copy(bounds, row.bounds);
    row.color[3] = 1;
}

constexpr khaoz_text_style plain{14, 0, 0, 0};

// 200 letters in 10 lines, and a frame around them.
void add_window(page& input, const open_font& font, const vector& bounds) {
    add_box(input, bounds);
    for (int line = 0; line < 10; ++line) {
        const std::u16string text =
            u"Window" + std::u16string(1, static_cast<char16_t>(u'0' + line)) + u"grows,letters";
        input.write(font.token(), text, {bounds[0] + 5.3F, bounds[1] + 4.6F + 19.3F * static_cast<float>(line)}, plain);
    }
}

using letter_place = std::tuple<uint32_t, float, float>;

// Where the letters of a call lie on their pages.
std::set<letter_place> letters_on_pages(const drawing& of) {
    std::set<letter_place> result;
    for (const run& batch : of.runs)
        for (const instance& item : std::span{of.items}.subspan(batch.first_instance, batch.count))
            if (item.meta[0] == KHAOZ_CANVAS_TEXT)
                result.emplace(batch.image.letters, item.parameters[0] + item.bounds[0],
                               item.parameters[1] + item.bounds[1]);
    return result;
}

} // namespace

TEST_SUITE("CanvasAtRest") {
    TEST_CASE("A mask follows the device extent of a moved at-rest layer") {
        page input;
        const vector bounds{3, 5, 20, 16};
        open_transform(input, {{2, 0, 4, 0}, {0, 2, 6, 0}});
        input.pictures.push_back({17, KHAOZ_CANVAS_POINT, 0});
        open_layer(input, bounds, turn({90, 1}), {KHAOZ_CANVAS_AT_REST});
        input.rows.back().data = 1;
        add_box(input, bounds);
        input.add(KHAOZ_CANVAS_LAYER_END);
        input.add(KHAOZ_CANVAS_TRANSFORM_END);
        plan display;
        display.read(input.list());
        REQUIRE(display.instances().size() == 2);
        const auto& composite = display.instances().back();
        CHECK(composite.extra[0] == vector{10, 16, 50, 48});
        CHECK(std::ranges::any_of(display.runs(), [](const run& draw) { return draw.image.mask == 17; }));
    }

    TEST_CASE("Without a scale or a turn a layer at rest is drawn like any other") {
        const open_font font{shipped_file()};
        const vector bounds{10.5F, 12.25F, 180, 200};
        plan display;
        for (const point move : {point{0, 0}, point{3, -2}, point{0.5F, 0}, point{0.5F, 0.5F}, point{-0.3F, 7.7F}}) {
            for (const float opacity : {1.0F, 0.5F}) {
                for (const float scale : {1.0F, 1.25F}) {
                    CAPTURE(move[0]);
                    CAPTURE(move[1]);
                    CAPTURE(opacity);
                    CAPTURE(scale);
                    const auto with = [&](uint32_t flags) {
                        page input;
                        input.open_scale(scale, {0.3F, 0});
                        open_layer(input, bounds, {{1, 0, move[0], 0}, {0, 1, move[1], 0}}, {flags, opacity});
                        add_window(input, font, bounds);
                        input.add(KHAOZ_CANVAS_LAYER_END);
                        input.add(KHAOZ_CANVAS_TRANSFORM_END);
                        return read(display, input);
                    };
                    const auto usual = with(0);
                    REQUIRE(usual.items.size() > 200);
                    CHECK(with(KHAOZ_CANVAS_AT_REST) == usual);
                }
            }
        }
    }

    TEST_CASE("A window that grows draws each letter once and ends with exact pixels") {
        const open_font font{shipped_file()};
        const vector bounds{20, 15, 180, 200};
        constexpr int frames = 10;
        const auto letters_made = [&](uint32_t flags) {
            plan display;
            std::set<letter_place> all;
            size_t first = 0;
            for (int frame = 0; frame <= frames; ++frame) {
                page input;
                const float scale = frame == frames ? 1 : 0.96F + 0.004F * static_cast<float>(frame);
                open_layer(input, bounds, growth(bounds, scale), {flags, 0.25F + 0.075F * static_cast<float>(frame)});
                add_window(input, font, bounds);
                input.add(KHAOZ_CANVAS_LAYER_END);
                const auto made = read(display, input);
                all.merge(letters_on_pages(made));
                if (frame == 0)
                    first = all.size();
                const auto& picture = made.items.back();
                if (flags != 0 && frame < frames) {
                    CHECK(picture.meta[0] == layer_composite);
                    CHECK(picture.mapping.x[0] == doctest::Approx(scale));
                }
            }
            return std::pair{first, all.size() - first};
        };
        const auto [first, later] = letters_made(KHAOZ_CANVAS_AT_REST);
        CHECK(first > 20);
        CHECK(later == 0);
        CHECK(letters_made(0).second > 5 * first);
    }

    TEST_CASE("The picture of a layer at rest goes through its transform on the device") {
        const vector bounds{10, 20, 40, 30};
        plan display;
        for (const transform& parent :
             {transform{{1, 0, 0, 0}, {0, 1, 0, 0}}, transform{{1.5F, 0, 7, 0}, {0, 1.25F, -3, 0}}, turn({20, 1.5F})}) {
            for (const transform& motion : {growth(bounds, 0.5F), growth(bounds, 1.75F), turn({30, 1})}) {
                page input;
                open_transform(input, parent);
                open_layer(input, bounds, motion, {KHAOZ_CANVAS_AT_REST});
                add_box(input, {12, 24, 5, 6});
                input.add(KHAOZ_CANVAS_LAYER_END);
                input.add(KHAOZ_CANVAS_TRANSFORM_END);
                const auto made = read(display, input);
                REQUIRE(made.items.size() == 2);
                const auto& box = made.items[0];
                const auto& picture = made.items[1];
                REQUIRE(picture.meta[0] == layer_composite);
                CHECK(made.runs.back().image.sampler == KHAOZ_CANVAS_LINEAR);
                // The content does not turn and does not take the scale of the layer.
                CHECK(axis_aligned(box.mapping));
                CHECK(std::hypot(box.mapping.x[0], box.mapping.y[0]) ==
                      doctest::Approx(std::hypot(parent.x[0], parent.y[0])).epsilon(0.03));
                for (const point corner : {point{12, 24}, point{17, 30}}) {
                    const auto in_layer = box.mapping.apply(corner);
                    const auto size = made.targets[1].size;
                    const auto on_picture =
                        point{picture.bounds[0] + in_layer[0] * (picture.bounds[2] - picture.bounds[0]) /
                                                      static_cast<float>(size.width),
                              picture.bounds[1] + in_layer[1] * (picture.bounds[3] - picture.bounds[1]) /
                                                      static_cast<float>(size.height)};
                    const auto shown = picture.mapping.apply(on_picture);
                    const auto expected = motion.then(parent).apply(corner);
                    CHECK(shown[0] == doctest::Approx(expected[0]));
                    CHECK(shown[1] == doctest::Approx(expected[1]));
                }
            }
        }
    }

    TEST_CASE("A layer at rest holds what its transform brings into view and no more") {
        const vector bounds{0, 0, 5000, 5000};
        const auto extent = [&](float scale) {
            page input;
            open_layer(input, bounds, {{scale, 0, 0, 0}, {0, scale, 0, 0}}, {KHAOZ_CANVAS_AT_REST});
            add_box(input, bounds);
            input.add(KHAOZ_CANVAS_LAYER_END);
            plan display;
            const auto made = read(display, input);
            return made.targets.size() == 2 ? made.targets[1].size : layer_size{};
        };
        // The target of the test is 2000 by 400.
        CHECK(extent(0.5F) == layer_size{4000, 800});
        CHECK(extent(2) == layer_size{1000, 200});
        CHECK(extent(0).width == 0);
    }

    TEST_CASE("Turned text needs a layer at rest and no text is higher than the limit") {
        const open_font font{shipped_file()};
        plan display;
        const auto write = [&](float size, const auto& open, uint32_t end) {
            page input;
            open(input);
            input.write(font.token(), u"A", {20, 20}, {size, 0, 0, 0});
            input.add(end);
            return refused(display, input, 1);
        };
        const vector bounds{0, 0, 200, 200};
        const auto turned = [](page& input) { open_transform(input, turn({5, 1})); };
        const auto resting = [&](page& input) { open_layer(input, bounds, turn({5, 1}), {KHAOZ_CANVAS_AT_REST}); };
        const auto twice = [](page& input) { input.open_scale(2); };
        CHECK(write(20, turned, KHAOZ_CANVAS_TRANSFORM_END) == KHAOZ_CANVAS_REASON_TRANSFORM);
        CHECK(write(20, resting, KHAOZ_CANVAS_LAYER_END) == KHAOZ_CANVAS_REASON_NONE);
        CHECK(write(256, twice, KHAOZ_CANVAS_TRANSFORM_END) == KHAOZ_CANVAS_REASON_NONE);
        CHECK(write(256.5F, twice, KHAOZ_CANVAS_TRANSFORM_END) == KHAOZ_CANVAS_REASON_TRANSFORM);

        page flagged;
        open_layer(flagged, bounds, {}, {KHAOZ_CANVAS_AT_REST | KHAOZ_CANVAS_SNAP});
        flagged.add(KHAOZ_CANVAS_LAYER_END);
        CHECK(refused(display, flagged, 0) == KHAOZ_CANVAS_REASON_FLAGS);
        page box;
        add_box(box, bounds);
        box.rows[0].flags = KHAOZ_CANVAS_AT_REST;
        CHECK(refused(display, box, 0) == KHAOZ_CANVAS_REASON_FLAGS);
    }
}
