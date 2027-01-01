#include "canvas_test_page.hpp"
#include "render/text/font_registry.hpp"
#include "render/text/pen.hpp"
#include "text_test_font.hpp"
#include "text_test_letter.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>
#include <map>
#include <memory>
#include <optional>
#include <string_view>
#include <vector>

namespace {

using namespace khaoz::render::canvas;
namespace text = khaoz::render::text;
using khaoz::test::canvas::page;
using khaoz::test::canvas::refused;
using khaoz::test::text::draw;
using khaoz::test::text::font_file;
using khaoz::test::text::icon_file;
using khaoz::test::text::open_font;
using khaoz::test::text::put16;
using khaoz::test::text::shipped_file;

// So little below halfway still goes on to the next place.
constexpr double tie = 1.0 / 256;

} // namespace

TEST_SUITE("CanvasText") {
    TEST_CASE("One call counts visible letters across text rows") {
        const open_font font{shipped_file()};
        page input;
        input.write(font.token(), u"HH", {2, 2}, {16, 0, 0, 0});
        input.write(font.token(), u"HH", {2, 20}, {16, 0, 0, 0});
        passes recording;
        recording.begin({120, 48});
        std::vector<clip> clips;
        std::vector<vector> interiors;
        const scope scopes{clips, interiors};
        text_rows batch{3};
        batch.begin(input.list().text);
        const text_target target{recording, scopes, 0, false};
        REQUIRE_NOTHROW(batch.read(input.rows[0], 0, target));
        try {
            batch.read(input.rows[1], 1, target);
            FAIL_CHECK("Accepted more visible letters than the call allows");
        } catch (const input_failure& failure) {
            CHECK(failure.reason == KHAOZ_CANVAS_REASON_COUNT);
            CHECK(failure.row == 1);
        }
    }

    TEST_CASE("The em limit applies to either axis of a transform") {
        const open_font font{shipped_file()};
        for (const bool horizontal : {false, true}) {
            CAPTURE(horizontal);
            for (const float stretch : {2.0F, 2.01F, 3.0F}) {
                CAPTURE(stretch);
                page input;
                auto& mapping = input.open_scale(1);
                mapping.extra[horizontal ? 0 : 5] = stretch;
                input.write(font.token(), u"H", {0, 0}, {256, 0, 0, 0});
                input.add(KHAOZ_CANVAS_TRANSFORM_END);
                plan display;
                CHECK(refused(display, input, 1) ==
                      (stretch == 2 ? KHAOZ_CANVAS_REASON_NONE : KHAOZ_CANVAS_REASON_TRANSFORM));
            }
        }
    }

    TEST_CASE("All letters of a line stand on one whole pixel") {
        const open_font font{shipped_file()};
        const float ascent = text::fonts().get(font.token())->metrics(14).ascent;
        for (const float scale : {1.0F, 1.25F, 1.5F, 2.0F}) {
            for (const float top : {3.0F, 3.2F, 3.45F, 3.7F}) {
                CAPTURE(scale);
                CAPTURE(top);
                page input;
                input.open_scale(scale, {0.3F, 0.4F});
                // Letters with a flat foot end on the baseline itself.
                input.write(font.token(), u"HATIXEFL", {5, top}, {14, 0, 0, 0});
                input.add(KHAOZ_CANVAS_TRANSFORM_END);
                plan display;
                display.read(input.list());
                REQUIRE(display.instances().size() == 8);
                const double exact = (double{top} + ascent) * scale + 0.4F;
                for (const auto& letter : display.instances())
                    CHECK(letter.bounds[3] == std::floor(exact + tie + 0.5));
            }
        }
    }

    TEST_CASE("Texts of several sizes with one baseline stand on one pixel row") {
        const open_font font{shipped_file()};
        for (const float scale : {1.0F, 1.25F, 1.5F}) {
            for (int step = 0; step < 512; ++step) {
                CAPTURE(scale);
                CAPTURE(step);
                const float baseline = 40 + static_cast<float>(step) / 256;
                page input;
                input.open_scale(scale);
                for (const float size : {11.0F, 14.3F, 27.7F})
                    input.write(font.token(), u"H", {5, baseline}, {size, 0, 0, 0}).flags = KHAOZ_CANVAS_BASELINE;
                input.add(KHAOZ_CANVAS_TRANSFORM_END);
                plan display;
                display.read(input.list());
                REQUIRE(display.instances().size() == 3);
                const float row = std::floor(baseline * scale + static_cast<float>(tie) + 0.5F);
                for (const auto& letter : display.instances())
                    CHECK(letter.bounds[3] == row);
            }
        }
    }

    TEST_CASE("A letter stands on the nearest quarter of a pixel and is drawn once for each quarter") {
        const open_font font{shipped_file()};
        page input;
        constexpr std::array<float, 8> places{10, 10.12F, 10.13F, 10.37F, 10.5F, 10.7F, 10.88F, 50.25F};
        constexpr std::array<int, 8> quarters{0, 0, 1, 1, 2, 3, 0, 1};
        constexpr std::array<float, 8> pixels{10, 10, 10, 10, 10, 10, 11, 50};
        for (const float x : places)
            input.write(font.token(), u"l", {x, 5}, {16, 0, 0, 0});
        plan display;
        display.read(input.list());
        REQUIRE(display.instances().size() == places.size());
        std::map<int, point> drawn;
        for (size_t index = 0; index < places.size(); ++index) {
            const auto& letter = display.instances()[index];
            const point on_page{letter.parameters[0] + letter.bounds[0], letter.parameters[1] + letter.bounds[1]};
            const auto [entry, first] = drawn.try_emplace(quarters[index], on_page);
            CHECK(entry->second == on_page);
            CHECK(std::abs(letter.bounds[0] - pixels[index]) <= 3);
        }
        CHECK(drawn.size() == 4);
        std::vector<point> all;
        all.reserve(drawn.size());
        for (const auto& [quarter, place] : drawn)
            all.push_back(place);
        std::ranges::sort(all);
        CHECK(std::ranges::adjacent_find(all) == all.end());
        CHECK(display.instances()[0].bounds == display.instances()[1].bounds);
        CHECK(display.instances()[6].bounds[0] == display.instances()[0].bounds[0] + 1);
    }

    TEST_CASE("A window that starts to fade keeps each letter on its pixel") {
        const open_font font{shipped_file()};
        for (const float scale : {1.0F, 1.25F, 1.5F}) {
            for (int step = 0; step < 64; ++step) {
                CAPTURE(scale);
                CAPTURE(step);
                const float place = 3 + static_cast<float>(step) / 40;
                const auto draw = [&](plan& display, uint32_t kind) {
                    page input;
                    auto& group = input.open_scale(scale, {0.3F, 0.7F});
                    group.kind = kind;
                    group.bounds[0] = group.bounds[1] = 1.7F;
                    group.bounds[2] = group.bounds[3] = 90;
                    group.parameters[0] = 0.5F;
                    input.write(font.token(), u"Ebene grau", {place, place}, {12, 0, 0, 0});
                    input.add(kind == KHAOZ_CANVAS_LAYER_BEGIN ? KHAOZ_CANVAS_LAYER_END : KHAOZ_CANVAS_TRANSFORM_END);
                    display.read(input.list());
                };
                plan still;
                draw(still, KHAOZ_CANVAS_TRANSFORM_BEGIN);
                plan fading;
                draw(fading, KHAOZ_CANVAS_LAYER_BEGIN);
                const auto letters = still.instances();
                REQUIRE(letters.size() == 9);
                REQUIRE(fading.instances().size() == 10);
                const auto& layer = fading.instances().back();
                for (size_t index = 0; index < letters.size(); ++index) {
                    const auto& moved = fading.instances()[index];
                    CHECK(moved.bounds[0] + layer.bounds[0] == letters[index].bounds[0]);
                    CHECK(moved.bounds[1] + layer.bounds[1] == letters[index].bounds[1]);
                    CHECK(moved.bounds[2] - moved.bounds[0] == letters[index].bounds[2] - letters[index].bounds[0]);
                    CHECK(moved.parameters[0] + moved.bounds[0] ==
                          letters[index].parameters[0] + letters[index].bounds[0]);
                }
            }
        }
    }

    TEST_CASE("The width that is measured is the width that is drawn") {
        // All figures of the shipped font are equally wide already.
        auto narrow_one = font_file::read(shipped_file());
        put16(narrow_one["hmtx"], narrow_one.advance_offset(U'1'), 700);
        const open_font font{narrow_one.write()};
        const auto face = text::fonts().get(font.token());
        constexpr std::u16string_view line = u"AVATAR  To 1171,5 T\u00f6ne  V";
        const auto last_place = [&](const khaoz_text_style& style, char32_t last, float scale) {
            const float wide = font.measure(line, style);
            const float advance = static_cast<float>(face->find(last).advance) * face->scale(style.size);
            const double quarters = std::floor(((20 + (double{wide} - advance)) * scale + tie) * 4 + 0.5);
            const double whole = std::floor(quarters / 4);
            const float units = face->scale(style.size) * scale;
            const text::letter_shape shape{
                face->find(last).index, units, {face->lines(), units}, static_cast<float>(quarters / 4 - whole)};
            return whole + draw(*face, shape).box.left;
        };
        for (const uint32_t flags :
             {uint32_t{0}, uint32_t{KHAOZ_TEXT_NO_KERNING}, uint32_t{KHAOZ_TEXT_EQUAL_FIGURES},
              uint32_t{KHAOZ_TEXT_COLLAPSE_SPACES}, uint32_t{KHAOZ_TEXT_ELLIPSIS},
              uint32_t{KHAOZ_TEXT_EQUAL_FIGURES} | KHAOZ_TEXT_COLLAPSE_SPACES | KHAOZ_TEXT_ELLIPSIS}) {
            for (const float spacing : {0.0F, 1.5F}) {
                for (const float scale : {1.0F, 1.5F}) {
                    CAPTURE(flags);
                    CAPTURE(spacing);
                    CAPTURE(scale);
                    const khaoz_text_style style{15, spacing, 0, flags};
                    page input;
                    input.open_scale(scale);
                    input.write(font.token(), line, {20, 8}, style);
                    input.add(KHAOZ_CANVAS_TRANSFORM_END);
                    plan display;
                    display.read(input.list());
                    REQUIRE(!display.instances().empty());
                    const char32_t last = (flags & KHAOZ_TEXT_ELLIPSIS) != 0 ? 0x2026 : U'V';
                    CHECK(display.instances().back().bounds[0] == last_place(style, last, scale));
                }
            }
        }
    }

    TEST_CASE("Thicker text has letters of its own and moves none of them") {
        const open_font font{shipped_file()};
        const std::u16string_view line = u"lHlHlHl";
        for (const float scale : {1.0F, 2.0F}) {
            page input;
            input.open_scale(scale);
            input.write(font.token(), line, {20, 8}, {16, 0, 0, 0});
            input.write(font.token(), line, {20, 8}, {16, 0, 0.5F, 0});
            input.write(font.token(), line, {20, 8}, {16, 0, 0.5F, 0});
            input.add(KHAOZ_CANVAS_TRANSFORM_END);
            plan display;
            display.read(input.list());
            const auto letters = display.instances();
            REQUIRE(letters.size() == 3 * line.size());
            for (size_t index = 0; index < line.size(); ++index) {
                const auto& exact = letters[index];
                const auto& thick = letters[line.size() + index];
                CHECK(thick.parameters != exact.parameters);
                CHECK(thick.parameters == letters[2 * line.size() + index].parameters);
                CHECK(thick.bounds[1] == exact.bounds[1]);
                CHECK(thick.bounds[3] == exact.bounds[3]);
                CHECK(std::abs(thick.bounds[0] + thick.bounds[2] - exact.bounds[0] - exact.bounds[2]) <= 1);
            }
            CHECK(font.measure(line, {16, 0, 0.5F, 0}) == font.measure(line, {16, 0, 0, 0}));
        }
    }

    TEST_CASE("An outline and a shadow lie around the letters that they belong to") {
        const open_font font{shipped_file()};
        for (const float scale : {1.0F, 2.0F}) {
            CAPTURE(scale);
            page input;
            input.open_scale(scale);
            // Its width is a whole number of pixels, and the deviation of its blur is half of its radius.
            input.write(font.token(), u"HI", {20, 8}, {16, 0, 0, 0});
            input.write(font.token(), u"HI", {20, 8}, {16, 0, 0, 0}).parameters[0] = 3;
            input.write(font.token(), u"HI", {20, 9}, {16, 0, 0, 0}).parameters[1] = 4;
            input.add(KHAOZ_CANVAS_TRANSFORM_END);
            plan display;
            display.read(input.list());
            const auto letters = display.instances();
            REQUIRE(letters.size() == 6);
            for (size_t index = 0; index < 2; ++index) {
                for (size_t side = 0; side < 4; ++side) {
                    const float outwards = side < 2 ? -scale : scale;
                    const float down = side % 2 == 1 ? scale : 0;
                    CHECK(letters[2 + index].bounds[side] == letters[index].bounds[side] + 3 * outwards);
                    CHECK(letters[4 + index].bounds[side] == letters[index].bounds[side] + 6 * outwards + down);
                }
            }
            CHECK(display.letters().use().pages == 1);
            CHECK(display.letters().use().bytes == uint64_t{1024} * 1024);
        }
    }

    TEST_CASE("Only letters that show are drawn and take room on a page") {
        const open_font font{shipped_file()};
        page input;
        auto& clip = input.add(KHAOZ_CANVAS_CLIP_BEGIN);
        clip.bounds[0] = 10.5F;
        clip.bounds[2] = 20;
        clip.bounds[3] = 100;
        input.write(font.token(), u"HHHHHHHHHH HHHHHHHHHH", {-66, 0}, {20, 0, 0, 0});
        input.add(KHAOZ_CANVAS_CLIP_END);
        input.write(font.token(), u"A", {-100, 0}, {20, 0, 0, 0});
        input.write(font.token(), u"A", {0, 500}, {20, 0, 0, 0});
        input.write(font.token(), u" \t", {5, 5}, {20, 0, 0, 0});
        input.write(font.token(), u"A", {5, 5}, {0, 0, 0, 0});
        input.open_scale(0);
        input.write(font.token(), u"A", {5, 5}, {20, 0, 0, 0});
        input.add(KHAOZ_CANVAS_TRANSFORM_END);
        plan display;
        display.read(input.list());
        REQUIRE(!display.instances().empty());
        CHECK(display.instances().size() <= 3);
        CHECK(display.instances().front().geometry[0] == 10.5F);
        for (const auto& letter : display.instances()) {
            CHECK(letter.geometry[0] >= 10.5F);
            CHECK(letter.geometry[2] <= 30.5F);
            CHECK(letter.scope_meta[0] == 0);
            CHECK(letter.scope_meta[1] == 1);
        }
        input.rows.erase(input.rows.begin(), input.rows.begin() + 3);
        plan empty;
        empty.read(input.list());
        CHECK(empty.letters().use().pages == 0);
    }

    TEST_CASE("Text with less than a sixteenth of a pixel draws nothing and is still checked") {
        const open_font letters{shipped_file()};
        const open_font icons{icon_file()};
        for (const auto* font : {&letters, &icons}) {
            for (const auto& [outline, soft] : {point{0, 0}, point{1, 0}, point{0, 2}}) {
                CAPTURE(outline);
                CAPTURE(soft);
                const auto written = [&](float size, float scale) {
                    page input;
                    input.open_scale(scale, {50, 50});
                    auto& row = input.write(font->token(), u"ww", {5, 5}, {size, 0, 0, 0});
                    row.parameters[0] = outline;
                    row.parameters[1] = soft;
                    input.add(KHAOZ_CANVAS_TRANSFORM_END);
                    return input;
                };
                plan display;
                const auto drawn = [&](float size, float scale) {
                    CHECK(refused(display, written(size, scale), 1) == KHAOZ_CANVAS_REASON_NONE);
                    return display.instances().size();
                };
                CHECK(drawn(0.001F, 1) == 0);
                CHECK(drawn(0.0624F, 1) == 0);
                CHECK(drawn(0.0626F, 1) == 2);
                CHECK(drawn(20, 0.0031F) == 0);
                CHECK(drawn(20, 0.0032F) == 2);
                CHECK(drawn(20, 1e-6F) == 0);
                CHECK(drawn(20, 0) == 0);

                for (const size_t side : {size_t{0}, size_t{5}}) {
                    auto flat = written(20, 1);
                    flat.rows[0].extra[side] = 0.001F;
                    CHECK(refused(display, flat, 1) == KHAOZ_CANVAS_REASON_NONE);
                    CHECK(display.instances().empty());
                }

                auto turned = written(0.001F, 1);
                turned.rows[0].extra[1] = 0.5F;
                CHECK(refused(display, turned, 1) == KHAOZ_CANVAS_REASON_TRANSFORM);
                auto wide = written(0.001F, 1);
                wide.rows[1].parameters[0] = 33;
                CHECK(refused(display, wide, 1) == KHAOZ_CANVAS_REASON_RANGE);
                auto empty = written(0.001F, 1);
                empty.texts[0].font = 0;
                CHECK(refused(display, empty, 1) == KHAOZ_CANVAS_REASON_FONT);
            }
        }
    }

    TEST_CASE("Letters under a rounded clip keep it") {
        const open_font font{shipped_file()};
        page input;
        auto& clip = input.add(KHAOZ_CANVAS_CLIP_BEGIN);
        clip.bounds[2] = clip.bounds[3] = 40;
        std::ranges::fill(clip.radii, 9.0F);
        input.write(font.token(), u"H", {2, 2}, {20, 0, 0, 0});
        input.add(KHAOZ_CANVAS_CLIP_END);
        plan display;
        display.read(input.list());
        REQUIRE(display.instances().size() == 1);
        CHECK(display.instances()[0].scope_meta[0] == 1);
        CHECK(display.instances()[0].scope_meta[1] == 0);
    }

    TEST_CASE("Boxes, one picture and letters share a draw in the order of the rows") {
        const open_font font{shipped_file()};
        page input;
        input.pictures = {{7, KHAOZ_CANVAS_POINT, 0}, {8, KHAOZ_CANVAS_POINT, 0}};
        const auto shape = [&](uint32_t kind, uint32_t picture) {
            auto& row = input.add(kind);
            row.bounds[2] = row.bounds[3] = 9;
            row.data = picture;
        };
        shape(KHAOZ_CANVAS_BOX, 0);
        input.write(font.token(), u"A", {5, 5}, {20, 0, 0, 0});
        shape(KHAOZ_CANVAS_PICTURE, 1);
        input.write(font.token(), u"B", {5, 5}, {20, 0, 0, 0});
        plan display;
        display.read(input.list());
        REQUIRE(display.runs().size() == 1);
        CHECK(display.runs()[0].image.texture == 7);
        CHECK(display.runs()[0].image.letters == 1);
        CHECK(display.runs()[0].first_image_row == 2);
        std::vector<uint32_t> kinds;
        for (const auto& item : display.instances())
            kinds.push_back(item.meta[0]);
        CHECK(kinds ==
              std::vector<uint32_t>{KHAOZ_CANVAS_BOX, KHAOZ_CANVAS_TEXT, KHAOZ_CANVAS_PICTURE, KHAOZ_CANVAS_TEXT});

        shape(KHAOZ_CANVAS_PICTURE, 2);
        input.write(font.token(), u"C", {5, 5}, {20, 0, 0, 0});
        display.read(input.list());
        REQUIRE(display.runs().size() == 2);
        CHECK(display.runs()[1].image.letters == 1);
        CHECK(display.runs()[1].count == 2);
    }

    TEST_CASE("An exact-height glyph does not borrow the fitted glyph from the same page") {
        const open_font font{shipped_file()};
        khaoz_text_glyph_bounds bounds{};
        REQUIRE(khaoz_text_font_glyph_bounds(font.token(), U'x', &bounds, nullptr) == KHAOZ_OK);
        const auto top_at = [&](float size, uint32_t flags, plan& display) {
            page input;
            input.write(font.token(), u"x", {10, 32 - text::fonts().get(font.token())->metrics(size).ascent},
                        {size, 0, 0, flags});
            display.read(input.list());
            REQUIRE(display.instances().size() == 1);
            return display.instances()[0].bounds[1];
        };
        plan display;
        bool changed = false;
        for (float size : {10.0F, 11.0F, 12.0F, 13.0F, 14.0F, 15.0F, 16.0F, 17.0F, 18.0F, 20.0F, 21.0F, 23.0F, 26.0F}) {
            const float fitted = top_at(size, 0, display);
            const float exact = top_at(size, KHAOZ_TEXT_NO_HEIGHT_FIT, display);
            CHECK(exact == std::floor(32 + bounds.top * size + 1.0F / 128));
            changed = changed || fitted != exact;
        }
        CHECK(changed);
    }

    TEST_CASE("A text row that cannot be drawn names its reason and its row") {
        const open_font font{shipped_file()};
        plan display;
        const auto with = [&](const auto& change) {
            page input;
            input.write(font.token(), u"A", {5, 5}, {20, 0, 0, 0});
            input.write(font.token(), u"AB", {5, 5}, {20, 0, 0, 0});
            change(input);
            return refused(display, input, 1);
        };
        constexpr float endless = std::numeric_limits<float>::infinity();
        CHECK(with([](page& input) { input.rows[1].data = 0; }) == KHAOZ_CANVAS_REASON_TABLE);
        CHECK(with([](page& input) { input.rows[1].data = 3; }) == KHAOZ_CANVAS_REASON_TABLE);
        CHECK(with([](page& input) { input.rows[1].flags = KHAOZ_CANVAS_SNAP; }) == KHAOZ_CANVAS_REASON_FLAGS);
        CHECK(with([](page& input) { input.rows[1].bounds[1] = endless; }) == KHAOZ_CANVAS_REASON_NONFINITE);
        CHECK(with([](page& input) { input.rows[1].color[2] = endless; }) == KHAOZ_CANVAS_REASON_NONFINITE);
        CHECK(with([](page& input) { input.texts[1].style.size = -1; }) == KHAOZ_CANVAS_REASON_NEGATIVE_SIZE);
        CHECK(with([](page& input) { input.texts[1].style.spacing = 1e9F; }) == KHAOZ_CANVAS_REASON_RANGE);
        CHECK(with([](page& input) { input.texts[1].style.thicken = endless; }) == KHAOZ_CANVAS_REASON_NONFINITE);
        CHECK(with([](page& input) { input.texts[1].style.thicken = -0.1F; }) == KHAOZ_CANVAS_REASON_RANGE);
        CHECK(with([](page& input) { input.texts[1].style.thicken = 16.1F; }) == KHAOZ_CANVAS_REASON_RANGE);
        CHECK(with([](page& input) { input.texts[1].style.flags = 32; }) == KHAOZ_CANVAS_REASON_FLAGS);
        CHECK(with([](page& input) { input.texts[1].start = 2; }) == KHAOZ_CANVAS_REASON_TEXT);
        CHECK(with([](page& input) { input.texts[1].start = 4; }) == KHAOZ_CANVAS_REASON_TEXT);
        CHECK(with([](page& input) { input.texts[1].unit_count = 0xffffffff; }) == KHAOZ_CANVAS_REASON_TEXT);
        CHECK(with([](page& input) { input.texts[1].font = 0; }) == KHAOZ_CANVAS_REASON_FONT);

        for (const size_t edge : {size_t{0}, size_t{1}}) {
            const auto with_edge = [&](float value) {
                return with([&](page& input) { input.rows[1].parameters[edge] = value; });
            };
            CHECK(with_edge(endless) == KHAOZ_CANVAS_REASON_NONFINITE);
            CHECK(with_edge(-0.1F) == KHAOZ_CANVAS_REASON_RANGE);
            CHECK(with_edge(32) == KHAOZ_CANVAS_REASON_NONE);
            CHECK(with_edge(32.1F) == KHAOZ_CANVAS_REASON_RANGE);
            for (const float value : {16.0F, 16.1F}) {
                page scaled;
                scaled.open_scale(2);
                scaled.write(font.token(), u"A", {5, 5}, {20, 0, 0, 0}).parameters[edge] = value;
                scaled.add(KHAOZ_CANVAS_TRANSFORM_END);
                CHECK(refused(display, scaled, 1) ==
                      (value == 16 ? KHAOZ_CANVAS_REASON_NONE : KHAOZ_CANVAS_REASON_RANGE));
                for (const size_t axis : {size_t{0}, size_t{5}}) {
                    CAPTURE(axis);
                    page stretched;
                    stretched.open_scale(1).extra[axis] = 2;
                    stretched.write(font.token(), u"A", {5, 5}, {20, 0, 0, 0}).parameters[edge] = value;
                    stretched.add(KHAOZ_CANVAS_TRANSFORM_END);
                    CHECK(refused(display, stretched, 1) ==
                          (value == 16 ? KHAOZ_CANVAS_REASON_NONE : KHAOZ_CANVAS_REASON_RANGE));
                }
            }
        }

        page collapsed;
        collapsed.open_scale(0);
        collapsed.write(font.token(), u"A", {5, 5}, {-1, 0, 0, 0});
        collapsed.add(KHAOZ_CANVAS_TRANSFORM_END);
        CHECK(refused(display, collapsed, 1) == KHAOZ_CANVAS_REASON_NEGATIVE_SIZE);
        page unused;
        unused.write(font.token(), u"A", {5, 5}, {20, 0, 0, 0});
        unused.texts.push_back({0, {20, 0, 0, 0}, 0, 1});
        CHECK(refused(display, unused, KHAOZ_CANVAS_NO_ROW) == KHAOZ_CANVAS_REASON_FONT);
    }
}
