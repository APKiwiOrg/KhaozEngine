#include "canvas_test_list.hpp"
#include "canvas_test_page.hpp"
#include "counted_allocations.hpp"
#include "text_test_font.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <vector>

namespace {

using namespace khaoz::render::canvas;

TEST_SUITE("CanvasMemory") {
    TEST_CASE("Clip and layer planning reuse storage when the warm row count changes") {
        constexpr size_t peak_boxes = 600;
        std::vector<khaoz_canvas_row> rows(peak_boxes + 4);
        khaoz_canvas_row box{};
        box.kind = KHAOZ_CANVAS_BOX;
        box.bounds[2] = box.bounds[3] = 8;
        std::ranges::fill(box.radii, 2.0F);
        std::ranges::fill(rows, box);

        auto make_frame = [&](size_t boxes) {
            rows[0].kind = KHAOZ_CANVAS_CLIP_BEGIN;
            rows[0].bounds[2] = rows[0].bounds[3] = 20;
            rows[1].kind = KHAOZ_CANVAS_LAYER_BEGIN;
            rows[1].bounds[2] = rows[1].bounds[3] = 20;
            rows[1].parameters[0] = 0.5F;
            rows[1].extra[0] = rows[1].extra[5] = 1;
            rows[boxes + 2].kind = KHAOZ_CANVAS_LAYER_END;
            rows[boxes + 3].kind = KHAOZ_CANVAS_CLIP_END;
            return display_list{.rows = std::span{rows}.first(boxes + 4), .output = {20, 20}};
        };

        plan display;
        display.read(make_frame(peak_boxes));
        const auto before = khaoz::test::scalar_allocations();
        display.read(make_frame(peak_boxes / 2));
        const auto smaller = display.instances().size();
        rows[peak_boxes / 2 + 2] = rows[peak_boxes / 2 + 3] = box;
        display.read(make_frame(peak_boxes));
        const auto after = khaoz::test::scalar_allocations();
        CHECK(smaller == peak_boxes / 2 + 1);
        CHECK(display.instances().size() == peak_boxes + 1);
        CHECK(after == before);
    }

    TEST_CASE("A frame with text, its outline, its shadow and a layer at rest allocates nothing when it comes again") {
        const khaoz::test::text::open_font font{khaoz::test::text::shipped_file()};
        khaoz::test::canvas::page input;
        auto& layer = input.add(KHAOZ_CANVAS_LAYER_BEGIN);
        layer.flags = KHAOZ_CANVAS_AT_REST;
        layer.bounds[2] = layer.bounds[3] = 300;
        layer.parameters[0] = 1;
        layer.extra[0] = layer.extra[5] = 0.96F;
        const auto write = [&] { return &input.write(font.token(), u"Window 27", {5, 5}, {16, 0, 0.4F, 0}); };
        auto* shadow = write();
        shadow->parameters[0] = 2;
        shadow->parameters[1] = 3;
        write()->parameters[0] = 2;
        write();
        input.add(KHAOZ_CANVAS_LAYER_END);
        plan display;
        display.read(input.list());
        const auto letters = display.instances().size();
        const auto before = khaoz::test::scalar_allocations();
        display.read(input.list());
        CHECK(khaoz::test::scalar_allocations() == before);
        CHECK(display.instances().size() == letters);
        CHECK(letters == 25);
    }

    TEST_CASE("A cleared list takes the same rows and pictures again without an allocation") {
        const khaoz::test::canvas::owned_list list;
        const auto frame = [&] {
            for (uint32_t row = 0; row < 300; ++row) {
                list.add({});
                static_cast<void>(list.picture(row % 90));
            }
            CHECK(list.arrays->picture_count == 90);
            list.clear();
        };
        frame();
        const auto before = khaoz::test::scalar_allocations();
        frame();
        CHECK(khaoz::test::scalar_allocations() == before);
    }

    TEST_CASE("A list that gets no memory says so and keeps what it has") {
        const khaoz::test::canvas::owned_list list;
        list.add({}).data = 7;
        REQUIRE(list.picture(40) == 1);
        const auto room = list.arrays->row_room;
        khaoz_canvas_refusal refusal{};
        for (size_t allowed = 0; allowed < 2; ++allowed) {
            CAPTURE(allowed);
            khaoz::test::fail_allocation_after(allowed);
            const auto status = list.reserve({.rows = room << (allowed + 1), .fills = 1}, &refusal);
            const bool pending = khaoz::test::allocation_failure_pending();
            khaoz::test::cancel_allocation_failure();
            REQUIRE(!pending);
            CHECK(status == KHAOZ_ERROR_OUT_OF_MEMORY);
            CHECK(refusal.reason == KHAOZ_CANVAS_REASON_ALLOCATION);
            CHECK(list.arrays->fill_room == 0);
            REQUIRE(list.arrays->row_count == 1);
            CHECK(list.arrays->rows[0].data == 7);
            CHECK(list.arrays->pictures[0].texture == 40);
        }
        CHECK(list.arrays->row_room == room << 2);
    }
}

} // namespace
