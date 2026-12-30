#include "counted_allocations.hpp"
#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/scene_dependency_store.hpp"
#include "worlddata/map/water_query_prepare.hpp"
#include "worlddata/map/water_scoped.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <fstream>
#include <new>
#include <ostream>
#include <string>

namespace {

void check_turned_cave_inventory() {
    using namespace map_prefab_inventory_trace;
    static constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    std::ifstream fixtures("fixtures/map/water-scoped-generated.tsv");
    std::string row;
    while (std::getline(fixtures, row) && !row.starts_with("scope\tpacked-turned-cave\t")) {
    }
    REQUIRE(fixtures);
    const auto metadata = columns<21>(row, '\t');
    const auto map = map_trace::opened(open_map::from_memory(metadata[20]));
    const auto& root = *map->lease().picture().root;
    const auto assets = verify_assets(source(root, "packed-turned-cave", "fixtures/map/water-scoped-files.json"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto generation = scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(generation));
    const scene_scope scope{{{}, {-2.F, -18.F}, {18.F, 2.F}, {}, {}, roles, {}, {}},
                            {-2., -100., -18., 18., 100., 2.},
                            scene_channels::water};
    const auto captured = acquire_scene(*map, std::get<std::shared_ptr<const scene_generation>>(generation), scope);
    REQUIRE(captured.scene);
    const auto& product = captured.scene->product();
    const auto& water = product.annotations().water;
    if (!water) {
        FAIL("the turned-cave fixture has no water");
        return;
    }
    const auto surface = captured.scene->surface_view();
    const membership_cold_view view(surface);
    const khaoz::fp::FpScope fp;
    const water_query_input input{water->bodies, water->media, product.context().water_sources(), product.transforms()};
    const auto before = khaoz::test::live_bytes();
    const auto result = prepare_water_query(fp, view, input);
    const auto live = khaoz::test::live_bytes() - before;
    REQUIRE(std::holds_alternative<water_query>(result));
    const auto& query = std::get<water_query>(result);
    CHECK(live <= static_cast<std::ptrdiff_t>(query.retained_bytes() + query.excluded_inventory()));
}

} // namespace

TEST_CASE("water cell allocations refuse without publishing a partial result" *
          doctest::test_suite("map_water_scoped_allocations")) {
    using namespace map_prefab_inventory_trace;
    namespace counted = khaoz::test;
    static constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/river/whole.json"));
    const auto& root = *map->lease().picture().root;
    const auto assets = verify_assets(source(root, "river"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto generation = scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(generation));
    const scene_scope scope{{{}, {0.25F, 0.25F}, {0.5F, 0.5F}, {}, {}, roles, {}, {}},
                            {0.25, -128., 0.25, 0.5, 128., 0.5},
                            scene_channels::water};
    auto captured = acquire_scene(*map, std::get<std::shared_ptr<const scene_generation>>(generation), scope);
    REQUIRE(captured.scene);
    const auto witness = std::make_shared<const scene_witness>(std::move(captured.witness));
    scene_acquisition_admission reference(captured.scene->limits());
    water_scoped_request reference_request{scope};
    reference_request.admission = &reference;
    const auto count_before = counted::scalar_allocations();
    const auto bytes_before = counted::live_bytes();
    const auto complete = compile_water_scoped(*map, *captured.scene, witness, reference_request);
    const auto attempts = counted::scalar_allocations() - count_before;
    const auto live = counted::live_bytes() - bytes_before;
    REQUIRE(complete.status == scoped_scene_status::complete_for_scope);
    REQUIRE_FALSE(complete.acquired.empty());
    CHECK(live <=
          static_cast<std::ptrdiff_t>(reference.counts().retained_bytes + complete.witness.excluded_inventory()));
    REQUIRE(attempts > 0);
    std::size_t refusals = 0;
    for (std::size_t at = 0; at < attempts; ++at) {
        CAPTURE(at);
        const auto allocations_before = counted::live_allocations();
        const auto bytes = counted::live_bytes();
        {
            scene_acquisition_admission admission(captured.scene->limits());
            water_scoped_request request{scope};
            request.admission = &admission;
            {
                counted::fail_allocation_after(at);
                const auto actual = compile_water_scoped(*map, *captured.scene, witness, request);
                const auto interrupted = !counted::allocation_failure_pending();
                counted::cancel_allocation_failure();
                REQUIRE(interrupted);
                CHECK(admission.counts().transient_bytes == 0);
                if (actual.status == scoped_scene_status::complete_for_scope) {
                    REQUIRE(actual.preparation);
                    CHECK(actual.witness.acquired().scope_digest == complete.witness.acquired().scope_digest);
                    CHECK(actual.acquired.size() == complete.acquired.size());
                } else {
                    ++refusals;
                    CHECK(actual.status == scoped_scene_status::out_of_memory);
                    if (const auto& failure = actual.finding; failure)
                        CHECK(failure->reason == refusal_reason::out_of_memory);
                    else
                        FAIL("the water allocation failure lost its reason");
                    CHECK_FALSE(actual.preparation);
                    CHECK(actual.acquired.empty());
                    CHECK(actual.visible.empty());
                }
            }
            CHECK(admission.counts().retained_bytes == 0);
        }
        CHECK(counted::live_allocations() == allocations_before);
        CHECK(counted::live_bytes() == bytes);
    }
    CHECK(refusals > 0);
    CHECK(compile_water_scoped(*map, *captured.scene, witness, {scope}).witness.acquired().scope_digest ==
          complete.witness.acquired().scope_digest);
}

TEST_CASE("water query allocation interruptions leave no debit or partial query" *
          doctest::test_suite("map_water_scoped_allocations")) {
    using namespace map_prefab_inventory_trace;
    namespace counted = khaoz::test;
    static constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/river/whole.json"));
    const auto& root = *map->lease().picture().root;
    const auto assets = verify_assets(source(root, "river"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto generation = scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(generation));
    const scene_scope scope{{{}, {0.25F, 0.25F}, {0.5F, 0.5F}, {}, {}, roles, {}, {}},
                            {0.25, -128., 0.25, 0.5, 128., 0.5},
                            scene_channels::water};
    const auto captured = acquire_scene(*map, std::get<std::shared_ptr<const scene_generation>>(generation), scope);
    REQUIRE(captured.scene);
    const auto& product = captured.scene->product();
    const auto& water = product.annotations().water;
    if (!water) {
        FAIL("the allocation fixture has no water");
        return;
    }
    const auto surface = captured.scene->surface_view();
    const membership_cold_view view(surface);
    const khaoz::fp::FpScope fp;
    water_query_input input{water->bodies, water->media, product.context().water_sources(), product.transforms()};
    scene_acquisition_admission reference(captured.scene->limits());
    input.admission = &reference;
    const auto count_before = counted::scalar_allocations();
    const auto complete = prepare_water_query(fp, view, input);
    const auto attempts = counted::scalar_allocations() - count_before;
    REQUIRE(std::holds_alternative<water_query>(complete));
    const auto& expected = std::get<water_query>(complete);
    REQUIRE(reference.counts().retained_bytes == expected.retained_bytes());
    REQUIRE(attempts > 0);
    for (std::size_t at = 0; at < attempts; ++at) {
        CAPTURE(at);
        const auto live = counted::live_allocations();
        const auto bytes = counted::live_bytes();
        {
            scene_acquisition_admission admission(captured.scene->limits());
            input.admission = &admission;
            counted::fail_allocation_after(at);
            const auto result = prepare_water_query(fp, view, input);
            const auto interrupted = !counted::allocation_failure_pending();
            counted::cancel_allocation_failure();
            REQUIRE(interrupted);
            REQUIRE(std::holds_alternative<refusal>(result));
            CHECK(std::get<refusal>(result).reason == refusal_reason::out_of_memory);
            CHECK(admission.counts().transient_bytes == 0);
            CHECK(admission.counts().retained_bytes == 0);
        }
        CHECK(counted::live_allocations() == live);
        CHECK(counted::live_bytes() == bytes);
    }
    input.admission = &reference;
    const auto retry = prepare_water_query(fp, view, input);
    REQUIRE(std::holds_alternative<water_query>(retry));
    CHECK(std::get<water_query>(retry).digest() == expected.digest());
    check_turned_cave_inventory();
}

TEST_CASE("cached water queries return replaced and failed preparation bytes" *
          doctest::test_suite("map_water_scoped_allocations")) {
    using namespace map_prefab_inventory_trace;
    namespace counted = khaoz::test;
    const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/river/whole.json"));
    const auto& root = *map->lease().picture().root;
    const auto assets = verify_assets(source(root, "river"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto generation = scene_generation::capture(*map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(generation));
    const auto& pinned = std::get<std::shared_ptr<const scene_generation>>(generation);
    const std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    const scene_scope scope{{{}, {0.25F, 0.25F}, {0.5F, 0.5F}, {}, {}, roles, {}, {}},
                            {0.25, -128., 0.25, 0.5, 128., 0.5},
                            scene_channels::water};
    const auto acquired = acquire_scene(*map, pinned, scope);
    REQUIRE(acquired.scene);
    const std::shared_ptr<const scoped_acquisition> view(acquired.scene, &acquired.scene->acquisition());
    const auto reads = view->view().reads;
    REQUIRE_FALSE(reads.empty());
    const auto key = reads.front().key;
    const auto profile = scene_query_key(scope.surfaces.limits);
    scene_acquisition_admission admission(acquired.scene->limits());
    scene_dependency_store store(*pinned, admission);
    const auto remember = [&](patch_key_view patch) {
        scene_dependency_store::payload_capture capture(store);
        using patch_owners = std::vector<std::shared_ptr<const scene_acquisition_admission::retention>>;
        store.remember_query(patch, profile, view, view->retained_bytes(), capture, patch_owners{});
    };
    const auto initial = store.cached_preparation_bytes();
    remember(key);
    const auto retained = store.cached_preparation_bytes();
    REQUIRE(retained > initial);
    remember(key);
    CHECK(store.cached_preparation_bytes() == retained);

    auto other = key;
    ++other.slot_x;
    bool interrupted = false;
    counted::fail_allocation_after(0);
    try {
        remember(other);
    } catch (const std::bad_alloc&) {
        interrupted = true;
    }
    counted::cancel_allocation_failure();
    REQUIRE(interrupted);
    CHECK(store.cached_preparation_bytes() == retained);
    auto query = admission.begin();
    CHECK(store.borrow_query(other, profile, query) == nullptr);
    remember(other);
    CHECK(store.cached_preparation_bytes() == retained + (retained - initial));
    CHECK(store.borrow_query(other, profile, query) == view);
}
