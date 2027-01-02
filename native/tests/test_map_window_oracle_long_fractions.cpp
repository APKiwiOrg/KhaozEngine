#include "map_window_oracle.hpp"
#include "map_window_oracle_findings.hpp"
#include "map_window_oracle_fixture.hpp"
#include "map_window_oracle_maps.hpp"
#include "map_window_oracle_sweep.hpp"
#include "map_window_oracle_windows.hpp"

#include "map_open_folder.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <cstdint>
#include <string>

using namespace map_window_oracle;

TEST_CASE("a window holds a ring whose records lie on cells with a long fraction" *
          doctest::test_suite("map_window_oracle_long_fractions")) {
    constexpr std::uint32_t rows = 19;
    sweep_counts counts;
    finding_groups groups;
    const auto start = std::chrono::steady_clock::now();
    for (std::uint32_t row = 0; row < rows; ++row) {
        CAPTURE(row);
        const auto generated = make_long_fraction_ring(row);
        save_sample("seed-long-fraction-" + std::to_string(row) + ".json", generated.document);
        if (export_only())
            continue;
        ++counts.maps;
        const auto map = map_trace::opened(open_map::from_memory(generated.document));
        const auto generation = capture_fixture(*map, generated.assets);
        probe_windows(row, generated.kind, generated.borders, [&](const scene_scope& scope) {
            const auto answer = compare_window(*map, generation, {"far-ring-long-fraction", row, scope},
                                               {.narrow = narrow_scene, .whole = whole_scene});
            count_window(answer, scope, counts, start);
            groups.observe(row, answer, scope);
        });
    }
    if (export_only())
        return;
    groups.report();
    MESSAGE("long fractions maps=" << counts.maps << " windows=" << counts.windows
                                   << " compared=" << counts.compared_windows);
    CHECK_MESSAGE(counts.first_difference.empty(), counts.first_difference);
    CHECK(counts.compared_windows == counts.windows);
    CHECK(counts.refused_windows == 0);
    CHECK(counts.compared[compared_kind::rooms] > 0);
}
