#include "failing_allocations.hpp"
#include "map_open_folder.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/scene_ground_search.hpp"
#include "worlddata/map/scene_preparation_inventory.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <memory>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>

namespace {

using namespace map_prefab_inventory_trace;
using map_session::number_of;

struct growth_counts {
    std::uint64_t retained;
    std::uint64_t peak;
};

constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};

struct growth_map {
    growth_map(std::string_view kind, std::string_view count) {
        const auto folder =
            std::filesystem::path("fixtures/map/scene-growth") / (std::string(kind) + "-" + std::string(count));
        document = map_trace::opened(open_map::from_file((folder / "whole.json").generic_string()));
        const auto asset_graph = document_graph(*document->lease().picture().root,
                                                [&](const asset_reference& row) { return file(folder / row.path); });
        const auto assets = verify_assets(asset_graph);
        REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
        auto captured = scene_generation::capture(*document, std::get<std::shared_ptr<const verified_assets>>(assets));
        REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
        generation = std::get<std::shared_ptr<const scene_generation>>(std::move(captured));
    }

    std::unique_ptr<open_map> document;
    std::shared_ptr<const scene_generation> generation;
};

growth_counts acquire_growth(std::string_view kind, std::string_view count) {
    const growth_map map(kind, count);
    const auto high = kind == "effective-patches" ? 1986.0F : 40.0F;
    scene_scope scope{};
    scope.draw = {-1, -64, -1, high, 32, 8};
    scope.channels = scene_channels::all;
    scope.surfaces.minimum = {-1.0F, -1.0F};
    scope.surfaces.maximum = {high, 8.0F};
    scope.surfaces.roles = roles;
    scope.surfaces.limits.page_reads = 256;
    scene_acquisition_admission admission({});
    auto scene = acquire_scene(*map.document, map.generation, scope, {}, {}, &admission);
    REQUIRE(scene.status == scoped_scene_status::complete_for_scope);
    const auto counts = admission.counts();
    if (kind == "generated") {
        REQUIRE(scene.scene);
        const auto bound = counts.retained_bytes + scene_publication_excluded_bytes(*scene.scene);
        const auto live = khaoz::test::live_bytes();
        scene.scene.reset();
        CHECK(live - khaoz::test::live_bytes() <= static_cast<std::ptrdiff_t>(bound));
        CHECK(admission.counts().retained_bytes == 0);
    }
    return {counts.retained_bytes, counts.peak_bytes};
}

} // namespace

TEST_CASE("native scene inventories grow within the managed row allowance" *
          doctest::test_suite("map_scene_acquisition_allocations")) {
    std::ifstream input("fixtures/map/scene-growth.tsv");
    REQUIRE(input.good());
    std::optional<std::pair<growth_counts, growth_counts>> smaller;
    std::string line;
    std::size_t pairs = 0;
    while (std::getline(input, line)) {
        const auto row = columns<5>(line, '\t');
        CAPTURE(row[0]);
        CAPTURE(row[1]);
        REQUIRE(row[2] == "CompleteForScope");
        const growth_counts managed{number_of<std::uint64_t>(row[3]), number_of<std::uint64_t>(row[4])};
        const auto native = acquire_growth(row[0], row[1]);
        CAPTURE(native.retained);
        CAPTURE(native.peak);
        CAPTURE(managed.retained);
        CAPTURE(managed.peak);
        CHECK(native.retained <= managed.retained);
        CHECK(native.peak <= managed.peak);
        if (!smaller)
            smaller.emplace(native, managed);
        else {
            const auto& [native_base, managed_base] = filled(smaller);
            CHECK(native.retained + managed_base.retained <= managed.retained + native_base.retained);
            CHECK(native.peak + managed_base.peak <= managed.peak + native_base.peak);
            smaller.reset();
            ++pairs;
        }
    }
    CHECK(pairs == 13);
}

TEST_CASE("the search of a window keeps nothing of the floors that it looks at" *
          doctest::test_suite("map_scene_acquisition_allocations")) {
    const growth_map map("native-surfaces", "32");
    space_scope window{};
    window.minimum = {1000.0F, 1000.0F};
    window.maximum = {1001.0F, 1001.0F};
    window.roles = roles;
    scene_ground_search search(*map.generation, window, false);
    std::size_t patches = 0;
    const auto live = khaoz::test::live_bytes();
    for (const auto* row : map.generation->metadata())
        if (row->key.kind == "Patch" && !search.finds(*row))
            ++patches;
    CHECK(khaoz::test::live_bytes() == live);
    CHECK(patches == 32);
}
