#include "failing_allocations.hpp"
#include "map_placement_trace_scene.hpp"
#include "worlddata/map/placement_window.hpp"
#include "worlddata/map/scene_preparation_inventory.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstdint>
#include <fstream>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>

TEST_CASE("interrupted placement row preparation leaves the acquired window reusable" *
          doctest::test_suite("map_placement_window_allocations")) {
    namespace map = khaoz::worlddata::map;
    const auto source =
        map_placement_trace::capture("fixtures/map/maps/cave/whole.json", map_placement_trace::full_window(), "cave");
    std::optional<map::scene_acquisition_admission> admission;
    admission.emplace(source.window.scene->limits());
    const auto run = [&] { return map::prepare_placement_window(*source.document, source.window, {}, &*admission); };
    const auto control = run();
    REQUIRE(control.product);
    REQUIRE(control.product->rows.size() == 1);
    const auto expected = control.product->rows.front().stamp;
    const auto clean = [&] {
        admission.emplace(source.window.scene->limits());
        const auto result = run();
        REQUIRE(result.product);
        REQUIRE(result.product->rows.size() == 1);
        CHECK(result.product->rows.front().stamp == expected);
    };
    khaoz::test::fail_each_allocation(clean, [&] {
        const auto result = run();
        if (result.status == map::scoped_scene_status::out_of_memory) {
            CHECK_FALSE(result.product);
            CHECK(admission->counts().retained_bytes == 0);
            CHECK(admission->counts().transient_bytes == 0);
            return true;
        }
        REQUIRE(result.product);
        return false;
    });
}

TEST_CASE("the managed placement windows account for the storage they keep" *
          doctest::test_suite("map_placement_window_allocations")) {
    namespace map = khaoz::worlddata::map;
    namespace trace = map_placement_trace;
    std::ifstream input("fixtures/map/placement-cell-windows.tsv");
    std::string line;
    REQUIRE(std::getline(input, line));
    const std::array<std::string_view, 1> tree{"tree"};
    const std::array clustered{map::placement_layer_routing{"props", tree, 0, true}};
    std::size_t windows = 0;
    while (std::getline(input, line)) {
        const auto fields = map_prefab_inventory_trace::columns<9>(line, '\t');
        CAPTURE(fields[0]);
        CAPTURE(fields[1]);
        CAPTURE(fields[2]);
        const auto peak = trace::trace_number(fields[4]);
        map::scene_acquisition_limits limits;
        limits.prepared_faces = static_cast<std::int32_t>(trace::trace_number(fields[3]));
        limits.demand.prepared_bytes = static_cast<std::int64_t>(peak);
        map::scene_acquisition_admission admission(limits);
        const bool saturate = fields[2].ends_with("-budget");
        auto source = trace::capture_window(fields[0], fields[1] == "border", saturate ? nullptr : &admission);
        auto workspace = admission.begin();
        if (saturate)
            workspace.reserve(peak);
        const auto layers = fields[2].starts_with("cluster") ? std::span<const map::placement_layer_routing>(clustered)
                                                             : std::span<const map::placement_layer_routing>{};
        const auto animated = fields[2] == "cluster-animated-budget" ? std::span<const std::string_view>(tree)
                                                                     : std::span<const std::string_view>{};
        const auto before = admission.counts();
        auto result = map::prepare_placement_window(*source.document, source.window, {layers, animated}, &admission);
        REQUIRE(static_cast<bool>(result.product) == fields[8].starts_with("CompleteForScope\t"));
        const auto held = admission.counts();
        std::uint64_t excluded = 0;
        if (result.product)
            for (const auto& cell : result.product->cells)
                excluded += map::scene_publication_excluded_bytes(*cell.scene);
        const auto allocated = khaoz::test::live_bytes();
        result.product.reset();
        const auto released = allocated - khaoz::test::live_bytes();
        REQUIRE(held.retained_bytes >= before.retained_bytes);
        CHECK(released <= static_cast<std::ptrdiff_t>(held.retained_bytes - before.retained_bytes + excluded));
        CHECK(admission.counts().retained_bytes == before.retained_bytes);
        CHECK(admission.counts().transient_bytes == before.transient_bytes);
        ++windows;
    }
    CHECK(windows >= 16);
}

TEST_CASE("a roof refusal and two held roof products share their live byte allowance" *
          doctest::test_suite("map_placement_window_allocations")) {
    namespace map = khaoz::worlddata::map;
    const auto source = map_placement_trace::capture_window("cave", false, nullptr);
    map::scene_acquisition_limits limits;
    map::scene_acquisition_admission admission(limits);
    const auto prepare = [&source](map::scene_acquisition_admission& work) {
        return map::prepare_placement_roofs(source.window, {}, true, &work);
    };
    const auto initial = khaoz::test::live_bytes();
    std::optional first{prepare(admission)};
    REQUIRE(std::holds_alternative<map::placement_roof_product>(*first));
    const auto held = admission.counts();
    CHECK(held.transient_bytes == 0);
    CHECK(held.retained_bytes >= static_cast<std::uint64_t>(khaoz::test::live_bytes() - initial));
    {
        const auto second = prepare(admission);
        REQUIRE(std::holds_alternative<map::placement_roof_product>(second));
        const auto both = admission.counts();
        CHECK(both.retained_bytes == 2 * held.retained_bytes);
        CHECK(both.transient_bytes == 0);
        CHECK(both.prepared_faces == 2 * held.prepared_faces);
        CHECK(both.peak_bytes > held.peak_bytes);
    }
    CHECK(admission.counts().retained_bytes == held.retained_bytes);
    first.reset();
    CHECK(admission.counts().retained_bytes == 0);
    CHECK(admission.counts().transient_bytes == 0);

    REQUIRE(held.prepared_faces > 1);
    limits.prepared_faces = static_cast<std::int32_t>(held.prepared_faces - 1);
    map::scene_acquisition_admission shorter(limits);
    const auto before = khaoz::test::live_bytes();
    khaoz::test::reset_peak_bytes();
    const auto failed = prepare(shorter);
    const auto& refusal = std::get<map::roof_prepare_result>(failed);
    REQUIRE(refusal.capacity);
    const auto& capacity = map::filled(refusal.capacity);
    CHECK(capacity.limit == map::roof_capacity_limit::prepared_faces);
    CHECK(capacity.demand == held.prepared_faces);
    const auto abandoned = shorter.counts();
    CHECK(abandoned.prepared_faces > 0);
    CHECK(abandoned.peak_bytes >= static_cast<std::uint64_t>(khaoz::test::peak_bytes() - before));
    CHECK(abandoned.retained_bytes == 0);
    CHECK(abandoned.transient_bytes == 0);
}
