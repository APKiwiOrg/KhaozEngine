#include "counted_allocations.hpp"
#include "khaoz/khaoz_producers.h"
#include "producer_result_fixture.hpp"
#include "producer_world_fixture.hpp"
#include "tiles_cover_fixture.hpp"
#include "window_plant_producer_fixture.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <utility>

namespace {

namespace test = khaoz::test;

/// Makes each allocation of a call fail in turn, up to the call that has enough of them.
template <class Result, class Call> void fail_each_allocation_of(Call call) {
    constexpr std::size_t most_allocations = 20'000;
    // The first call fills what the version and the token table keep.
    test::producer_answer<Result> result;
    REQUIRE(call(result.out()) == KHAOZ_OK);
    REQUIRE(result.end() == KHAOZ_OK);
    for (std::size_t allowed = 0;; ++allowed) {
        REQUIRE(allowed < most_allocations);
        CAPTURE(allowed);
        const auto live = test::live_allocations();
        auto* const out = result.out();
        test::fail_allocation_after(allowed);
        const auto status = call(out);
        const bool failed = !test::allocation_failure_pending();
        test::cancel_allocation_failure();
        if (status == KHAOZ_OK) {
            CHECK(test::live_allocations() > live);
            CHECK(result.end() == KHAOZ_OK);
            REQUIRE(test::live_allocations() == live);
            // std::stable_sort does without the buffer that it cannot have.
            if (failed)
                continue;
            return;
        }
        REQUIRE(failed);
        REQUIRE(status == KHAOZ_ERROR_OUT_OF_MEMORY);
        REQUIRE(result.untouched());
        REQUIRE(test::live_allocations() == live);
    }
}

/// Two triangles of one mesh, enough for every stream of a cluster.
khaoz_status merge_triangles(khaoz_producers_prop_cluster_result* result) {
    std::array<khaoz_producers_model_vertex, 3> corners{};
    corners[1].position[0] = corners[2].position[1] = 1.0F;
    const std::array<std::uint32_t, 3> indices{0, 1, 2};
    const khaoz_producers_prop_mesh mesh{corners.data(), indices.data(), 3, 3};
    const std::array<khaoz_producers_prop_placement, 2> placements{
        {{{0.0F, 0.0F, 0.0F}, 1.0F, 0.0F, 0}, {{4.0F, 0.0F, 0.0F}, 1.0F, 1.0F, 0}}};
    khaoz_producers_prop_cluster_desc desc{};
    desc.byte_size = sizeof(desc);
    desc.abi_version = khaoz_native_abi_version();
    desc.placements = placements.data();
    desc.meshes = &mesh;
    desc.placement_count = 2;
    desc.mesh_count = 1;
    desc.placement_stride = sizeof(khaoz_producers_prop_placement);
    desc.mesh_stride = sizeof(khaoz_producers_prop_mesh);
    desc.vertex_stride = sizeof(khaoz_producers_model_vertex);
    desc.cell = 0.5F;
    return khaoz_producers_prop_cluster(&desc, result);
}

} // namespace

TEST_SUITE("RenderProducersMemory") {
    TEST_CASE("a call whose allocation fails hands out no token and keeps no memory") {
        SUBCASE("prop cluster") { fail_each_allocation_of<khaoz_producers_prop_cluster_result>(merge_triangles); }

        SUBCASE("window plants") {
            const test::window_plant_bindings bindings;
            auto chunk = test::make_test_plant_chunk();
            chunk->columns.transforms = {test::test_plant_at({0, 0, 0})};
            chunk->columns.ranks = {0.5F};
            chunk->columns.model_indices = {0};
            chunk->models = {1};
            test::test_plant_window window(std::move(chunk));
            const auto desc = bindings.desc(0);
            fail_each_allocation_of<khaoz_producers_window_plants_result>(
                [&](auto* result) { return khaoz_producers_window_plants(window.token, &desc, result); });

            using answer = test::producer_answer<khaoz_producers_window_plants_result>;
            answer retained;
            const auto token = window.token;
            auto* const out = retained.out();
            test::on_next_allocation([](void* context) { static_cast<test::test_plant_window*>(context)->release(); },
                                     &window);
            const auto status = khaoz_producers_window_plants(token, &desc, out);
            test::on_next_allocation(nullptr, nullptr);
            REQUIRE(status == KHAOZ_OK);
            CHECK(window.token == 0);
            CHECK(retained->instance_count == 3);
            CHECK(khaoz_producers_window_plants(token, &desc, retained.out()) == KHAOZ_ERROR_STALE_HANDLE);
        }

        auto layer = test::cover::grass_on();
        layer.spacing = 8.0F;
        auto input = test::cover::planted_world({{0, 0}}, {layer});
        test::add_roofed_room(input);
        test::handover_document document;
        const auto world = document.prepare_world(input);

        SUBCASE("ground cover") {
            khaoz_producers_ground_cover_desc desc{};
            desc.byte_size = sizeof(desc);
            desc.abi_version = khaoz_native_abi_version();
            desc.context = world.context;
            fail_each_allocation_of<khaoz_producers_ground_cover_result>(
                [&](auto* result) { return khaoz_producers_ground_cover(world.lease.token, &desc, result); });
        }

        SUBCASE("tile ground") {
            const std::array<khaoz_producers_material_slot, 2> slots{{{0, 0, 0}, {test::cover::soil_key, 0, 1}}};
            khaoz_producers_tile_ground_desc desc{};
            desc.byte_size = sizeof(desc);
            desc.abi_version = khaoz_native_abi_version();
            desc.context = world.context;
            desc.flags = KHAOZ_PRODUCERS_TILE_GROUND_COARSE;
            desc.feather_width_metres = 0.2F;
            desc.slots = slots.data();
            desc.slot_count = static_cast<std::uint32_t>(slots.size());
            fail_each_allocation_of<khaoz_producers_tile_ground_result>(
                [&](auto* result) { return khaoz_producers_tile_ground(world.lease.token, &desc, result); });
        }

        SUBCASE("interiors") {
            const auto name_meshes = [&](auto* result) {
                return khaoz_producers_tile_interiors_meshes(world.lease.token, &world.context, result);
            };
            fail_each_allocation_of<khaoz_producers_interior_meshes_result>(name_meshes);

            test::producer_answer<khaoz_producers_interior_meshes_result> named;
            REQUIRE(name_meshes(named.out()) == KHAOZ_OK);
            REQUIRE(named->name_count == 1);
            const khaoz_producers_interior_mesh unread{};
            khaoz_producers_tile_interiors_desc desc{};
            desc.byte_size = sizeof(desc);
            desc.abi_version = khaoz_native_abi_version();
            desc.window_min_z = -16.0F;
            desc.cell_metres = 0.25F;
            desc.cells = 64;
            desc.mesh_count = 1;
            desc.meshes = &unread;
            fail_each_allocation_of<khaoz_producers_tile_interiors_result>(
                [&](auto* result) { return khaoz_producers_tile_interiors(named->token, &desc, result); });

            // The first allocation of the call comes after it has taken its share of the names.
            using field = test::producer_answer<khaoz_producers_tile_interiors_result>;
            using names = test::producer_answer<khaoz_producers_interior_meshes_result>;
            field undisturbed, crossed;
            REQUIRE(khaoz_producers_tile_interiors(named->token, &desc, undisturbed.out()) == KHAOZ_OK);
            const auto token = named->token;
            auto* const out = crossed.out();
            test::on_next_allocation([](void* held) { static_cast<void>(static_cast<names*>(held)->end()); }, &named);
            const auto status = khaoz_producers_tile_interiors(token, &desc, out);
            test::on_next_allocation(nullptr, nullptr);
            REQUIRE(status == KHAOZ_OK);
            CHECK(named.untouched());
            const auto bytes = std::size_t{4} * 64 * 64;
            CHECK(test::bytes_of(crossed->texels, bytes) == test::bytes_of(undisturbed->texels, bytes));
            CHECK(khaoz_producers_tile_interiors(token, &desc, crossed.out()) == KHAOZ_ERROR_STALE_HANDLE);
        }
    }
}
