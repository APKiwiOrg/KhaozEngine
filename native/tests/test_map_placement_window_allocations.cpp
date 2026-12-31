#include "failing_allocations.hpp"
#include "map_placement_trace_scene.hpp"
#include "worlddata/map/scene_preparation_inventory.hpp"
#include "worlddata/map/window_bytes.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <fstream>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;
namespace counted = khaoz::test;

std::vector<std::string> window_rows() {
    std::ifstream input("fixtures/map/placement-cell-windows.tsv");
    std::vector<std::string> lines;
    for (std::string line; std::getline(input, line);)
        lines.push_back(line);
    REQUIRE(lines.size() > 1);
    lines.erase(lines.begin());
    return lines;
}

std::vector<khaoz::worlddata::digest256> stamps_of(const map_placement_trace::window_choice& run) {
    std::vector<khaoz::worlddata::digest256> stamps;
    const auto* rows = run.placements->rows();
    REQUIRE(rows != nullptr);
    stamps.reserve(rows->rows.size() + rows->cells.size());
    for (const auto& row : rows->rows)
        stamps.push_back(row.stamp.value);
    for (const auto& cell : rows->cells)
        stamps.push_back(cell.stamp.value);
    if (const auto* plants = run.plants->rows()) {
        stamps.reserve(stamps.size() + 2 * plants->chunks.size());
        for (const auto& chunk : plants->chunks) {
            stamps.push_back(khaoz::worlddata::sha256(std::as_bytes(std::span(chunk->digest))));
            if (chunk->summary)
                stamps.push_back(khaoz::worlddata::sha256(std::as_bytes(std::span(chunk->summary->digest))));
        }
    }
    return stamps;
}

/// Ends a product and compares what it frees with what the ledger gets back. The object itself belongs to the caller.
template <typename Product>
void check_own_storage(std::unique_ptr<Product>& product, const map::window_preparation& window) {
    const auto live = counted::live_bytes();
    const auto held = map_placement_trace::held(window);
    product.reset();
    const auto freed = live - counted::live_bytes() - static_cast<std::ptrdiff_t>(sizeof(Product));
    CHECK(freed <= static_cast<std::ptrdiff_t>(held - map_placement_trace::held(window)));
}

/// Each allocation near an end of a piece and some between them. The long middles are acquisitions and roofs, whose own
/// suites fail every allocation.
std::vector<std::size_t> chosen_allocations(std::span<const std::size_t> pieces) {
    constexpr std::size_t near = 64;
    constexpr std::size_t stride = 13;
    std::vector<std::size_t> chosen;
    std::size_t begin = 0;
    for (const auto made : pieces) {
        for (std::size_t at = 0; at < made; ++at)
            if (at < near || made - at <= near || at % stride == 0)
                chosen.push_back(begin + at);
        begin += made;
    }
    return chosen;
}

/// Makes one window again and again, each time without one of the chosen allocations.
void fail_each_allocation(std::span<const std::string_view> fields, const map_placement_trace::opened_window& source,
                          std::size_t cells) {
    std::vector<khaoz::worlddata::digest256> whole;
    std::vector<std::size_t> pieces;
    // The first run fills what the process keeps, the second one counts.
    for (int run = 0; run < 2; ++run) {
        pieces.clear();
        pieces.reserve(64);
        const map_placement_trace::window_choice choice(fields, *source.generation);
        auto before = counted::scalar_allocations();
        map::window_preparation window(*source.document, source.generation, source.scope, choice.limits,
                                       choice.products);
        const auto count = [&] {
            const auto now = counted::scalar_allocations();
            pieces.push_back(now - std::exchange(before, now));
        };
        count();
        while (window.advance() == map::window_state::working)
            count();
        count();
        REQUIRE(window.state() == map::window_state::whole);
        whole = stamps_of(choice);
        REQUIRE(choice.placements->rows()->cells.size() == cells);
        REQUIRE_FALSE(choice.plants->rows()->chunks.empty());
    }
    // A cache of the ground may fail and leave the rows as they are, so a window may also be whole after a failure.
    std::size_t refusals = 0;
    for (const auto allowed : chosen_allocations(pieces)) {
        CAPTURE(allowed);
        const map_placement_trace::window_choice choice(fields, *source.generation);
        const auto baseline = counted::live_allocations();
        bool failed = false;
        {
            counted::fail_allocation_after(allowed);
            map::window_preparation window(*source.document, source.generation, source.scope, choice.limits,
                                           choice.products);
            const auto state = map_placement_trace::finish(window);
            failed = !counted::allocation_failure_pending();
            counted::cancel_allocation_failure();
            if (state == map::window_state::whole) {
                REQUIRE(stamps_of(choice) == whole);
            } else {
                REQUIRE(map::filled(window.failure()).status == map::window_status::out_of_memory);
                REQUIRE(map_placement_trace::held(window) == 0);
                REQUIRE(choice.placements->rows() == nullptr);
                REQUIRE(choice.plants->rows() == nullptr);
                ++refusals;
            }
        }
        REQUIRE(failed);
        if (choice.placements->rows() == nullptr)
            REQUIRE(counted::live_allocations() == baseline);
    }
    CHECK(refusals > 0);
}

} // namespace

TEST_CASE("a window of cells and plants that runs out of memory gives everything back" *
          doctest::test_suite("map_placement_window_allocations")) {
    const auto lines = window_rows();
    // Cells of both kinds with a chunk of plants, then a cell beside a placement that is drawn as a plant.
    for (const std::string_view start :
         {"shore\tborder\tcluster+plants\t", "shore-two-layers\tfull\tcluster-placed+plants\t"}) {
        CAPTURE(start);
        const auto line = std::ranges::find_if(lines, [start](const auto& row) { return row.starts_with(start); });
        REQUIRE(line != lines.end());
        const auto fields = map_prefab_inventory_trace::columns<24>(*line, '\t');
        auto source = map_placement_trace::open_window(fields[0], fields[1] == "border", fields[2]);
        if (fields[0] == "shore") {
            // The smallest window that still has both kinds of cells and a chunk with plants.
            source.scope.draw = {1, -4, 0, 2, 4, 1};
            source.scope.surfaces.minimum = {1, 0};
            source.scope.surfaces.maximum = {2, 1};
        }
        fail_each_allocation(fields, source, fields[0] == "shore" ? 2 : 1);
    }
}

TEST_CASE("the products of a window account for the storage they keep" *
          doctest::test_suite("map_placement_window_allocations")) {
    std::size_t whole = 0;
    for (const auto& line : window_rows()) {
        const auto fields = map_prefab_inventory_trace::columns<24>(line, '\t');
        CAPTURE(fields[0]);
        CAPTURE(fields[1]);
        CAPTURE(fields[2]);
        const auto source = map_placement_trace::open_window(fields[0], fields[1] == "border", fields[2]);
        map_placement_trace::window_choice choice(fields, *source.generation);
        map::window_preparation window(*source.document, source.generation, source.scope, choice.limits,
                                       choice.products);
        if (map_placement_trace::finish(window) != map::window_state::whole)
            continue;
        const auto* rows = choice.placements->rows();
        REQUIRE(rows != nullptr);
        // The scenes are charged with some room, which would hide what a product forgets to charge.
        std::vector<std::shared_ptr<const map::scoped_scene>> scenes{rows->scene};
        for (const auto& cell : rows->cells)
            scenes.push_back(cell.scene);
        // The roofs have some room too, so the lists of the rows are also compared on their own.
        auto lists = sizeof(*rows) + map::text_list_bytes(rows->layer_ids) + map::list_bytes(rows->rows) +
                     map::list_bytes(rows->cells) + map::list_bytes(rows->routes);
        for (const auto& cell : rows->cells)
            lists += map::list_bytes(cell.welds) + map::list_bytes(cell.outlines);
        CHECK(rows->charge.bytes() >= lists);
        std::uint64_t excluded = 0;
        for (const auto& scene : scenes)
            excluded += map::scene_publication_excluded_bytes(*scene);
        const auto held = map_placement_trace::held(window);
        const auto allocated = counted::live_bytes();
        check_own_storage(choice.placements, window);
        check_own_storage(choice.plants, window);
        scenes.clear();
        CHECK(allocated - counted::live_bytes() <= static_cast<std::ptrdiff_t>(held + excluded));
        CHECK(map_placement_trace::held(window) == 0);
        ++whole;
    }
    CHECK(whole > 0);
}

TEST_CASE("a roof refusal and two held roof products share their live byte allowance" *
          doctest::test_suite("map_placement_window_allocations")) {
    const auto opened = map_placement_trace::open_window("cave", false);
    const auto source = map::acquire_scene(*opened.document, opened.generation, opened.scope);
    REQUIRE(source.scene);
    map::scene_acquisition_limits limits;
    map::scene_acquisition_admission admission(limits);
    const auto prepare = [&source](map::scene_acquisition_admission& work) {
        return map::prepare_placement_roofs(source, {}, true, &work);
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
