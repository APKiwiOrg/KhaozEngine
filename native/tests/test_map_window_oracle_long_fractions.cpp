#include "map_window_oracle.hpp"
#include "map_window_oracle_findings.hpp"
#include "map_window_oracle_fixture.hpp"
#include "map_window_oracle_maps.hpp"
#include "map_window_oracle_sweep.hpp"
#include "map_window_oracle_windows.hpp"

#include "map_open_folder.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <chrono>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <ostream>
#include <span>
#include <string>

using namespace map_window_oracle;

namespace {

/// An exact number other than zero is at least 2^-62, so no answer can state a border closer to zero.
bool beyond_exact_numbers(const scene_scope& scope) {
    const auto& low = scope.surfaces.minimum;
    const auto& high = scope.surfaces.maximum;
    return std::ranges::any_of(std::array{low.x, low.z, high.x, high.z},
                               [](float border) { return border != 0 && std::abs(border) < 0x1p-62F; });
}

} // namespace

TEST_CASE("a window over cells with a long fraction equals the whole map" *
          doctest::test_suite("map_window_oracle_long_fractions")) {
    sweep_counts counts;
    finding_groups groups;
    std::size_t beyond = 0;
    const auto start = std::chrono::steady_clock::now();
    for (std::uint32_t row = 0; row < long_fraction_rows; ++row) {
        CAPTURE(row);
        const auto [generated, window_seed] = make_long_fraction_map(row);
        save_sample("seed-long-fraction-" + std::to_string(row) + ".json", generated.document);
        if (export_only())
            continue;
        ++counts.maps;
        const auto map = map_trace::opened(open_map::from_memory(generated.document));
        const auto generation = capture_fixture(*map, generated.assets);
        const auto check = [&](const scene_scope& scope) {
            const auto answer = compare_window(*map, generation, {"long-fraction", row, scope},
                                               {.narrow = narrow_scene, .whole = whole_scene});
            count_window(answer, scope, counts, start);
            beyond += beyond_exact_numbers(scope);
            groups.observe(row, answer, scope);
        };
        probe_windows(window_seed, generated.kind, generated.borders, check, zero_border::next_float);
    }
    if (export_only())
        return;
    groups.report();
    MESSAGE("long fractions maps=" << counts.maps << " windows=" << counts.windows
                                   << " compared=" << counts.compared_windows << " beyond exact numbers=" << beyond);
    CHECK_MESSAGE(counts.first_difference.empty(), counts.first_difference);
    CHECK(beyond > 0);
    // No room is prepared over cells of five nanometres, and these windows ask for nothing else.
    constexpr std::size_t only_rooms = 6;
    CHECK(shared_refusals(std::span(&counts, 1)) == "rooms NotRepresentable in " + std::to_string(only_rooms) +
                                                        ", scene NotRepresentable in " + std::to_string(beyond));
    CHECK(counts.compared_windows == counts.windows - beyond - only_rooms);
    CHECK(counts.compared[compared_kind::rooms] > 0);
    CHECK(counts.compared[compared_kind::triangles] > 0);
}
