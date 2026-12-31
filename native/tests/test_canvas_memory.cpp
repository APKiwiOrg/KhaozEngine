#include "counted_allocations.hpp"
#include "render/canvas/canvas_plan.hpp"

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
        box.bounds[2] = box.bounds[3] = 3;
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
}

} // namespace
