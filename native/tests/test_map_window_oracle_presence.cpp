#include "map_window_oracle_fixture.hpp"
#include "map_window_oracle_windows.hpp"

#include "map_open_folder.hpp"

#include <doctest/doctest.h>

namespace {

using namespace map_window_oracle;

comparison compare_presence(std::string_view document, const window_case& window) {
    save_sample("seed-" + std::string(window.map) + ".json", document);
    if (export_only())
        return {outcome::equal, {}};
    const auto map = map_trace::opened(open_map::from_memory(document));
    return compare_window(*map, capture_fixture(*map, {}), window, {.narrow = narrow_scene, .whole = whole_scene});
}

} // namespace

TEST_CASE("an opening in the window is held without a link" * doctest::test_suite("map_window_oracle_presence")) {
    const window_case window{"unlinked-opening", 0, scope_for(.75F, .75F, 1.25F, 1.25F, scene_channels::rooms)};
    const auto answer = compare_presence(make_unlinked_opening_map(), window);
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
}

TEST_CASE("the whole footprint of a cell inside the window is held" *
          doctest::test_suite("map_window_oracle_presence")) {
    const window_case window{"grounded-room", 0, scope_for(-63.75F, -63.75F, -63.25F, -63.25F, scene_channels::rooms)};
    const auto answer = compare_presence(make_map(0).document, window);
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
}

TEST_CASE("the ground of a present raw cell is not held only for its rim" *
          doctest::test_suite("map_window_oracle_presence")) {
    const window_case window{"drawable-cell", 0, scope_for(2, 2, 2.25F, 2.25F, scene_channels::terrain)};
    const auto answer = compare_presence(make_slanted_soft_map(false), window);
    CHECK_MESSAGE(answer.result == outcome::equal, answer.description);
    if (!export_only()) {
        CHECK(answer.cut.narrow_triangles > 0);
        CHECK(answer.cut.whole_triangles > 0);
    }
}
