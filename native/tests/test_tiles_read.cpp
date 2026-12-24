#include "khaoz/khaoz_terrain.h"
#include "khaoz/khaoz_tiles.h"
#include "khaoz/khaoz_worldstore.h"
#include "khaoz/worlddata/read.hpp"
#include "tiles_channel_edits.hpp"
#include "tiles_channel_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_product_reads.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worldstore_test_document.hpp"

#include <algorithm>
#include <cstdint>
#include <latch>
#include <limits>
#include <memory>
#include <optional>
#include <ostream>
#include <thread>
#include <utility>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata;
namespace test = khaoz::test;
namespace channels = khaoz::test::channels;
using channels::digests_of;
using channels::every_channel;
using channels::generations_of;
using channels::home;
using terrain::chunk_grid_request;
using terrain::chunk_sample_grid;
using tiles::region_read_request;

/// What the managed side passes on. Its lease may end as soon as the version is taken.
struct handed_over {
    khaoz_worldstore_token token;
    std::uint64_t generation;
};

/// The version of a live lease, if it is the one that the lease names.
version_lease take(const handed_over& lease, std::weak_ptr<const version>& kept) {
    std::shared_ptr<const version> snapshot;
    if (acquire_leased_version(lease.token, snapshot) != KHAOZ_OK || snapshot->generation() != lease.generation)
        return {};
    kept = snapshot;
    return version_lease(std::move(snapshot));
}

struct ground_document {
    test::OwnedWorldDocument document;

    void set_height(float height) const {
        constexpr auto infinity = std::numeric_limits<float>::infinity();
        const khaoz_terrain_biome_band band{-infinity, infinity, height, 0, 0, {}};
        khaoz_terrain_config_desc config{};
        config.byte_size = sizeof(config);
        config.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        config.bands = &band;
        config.band_count = 1;
        REQUIRE(khaoz_terrain_set_config(document.token, &config) == KHAOZ_OK);
    }

    [[nodiscard]] khaoz_worldstore_lease_info lease() const {
        khaoz_worldstore_lease_info info{};
        REQUIRE(khaoz_worldstore_lease_current(document.token, &info) == KHAOZ_OK);
        return info;
    }
};

/// One batch of the renderer.
struct render_batch {
    handed_over tile_lease, ground_lease;
    region_read_request request;
    chunk_grid_request chunk;
};

struct hand_over {
    std::latch taken{1}, leases_ended{1};
};

/// A worker that takes both versions while the leases live and reads after they have ended.
struct batch_reader {
    std::weak_ptr<const version> tiles_kept, ground_kept;
    khaoz_status checked = KHAOZ_ERROR_UNSUPPORTED, late_tiles = KHAOZ_OK, late_ground = KHAOZ_OK;
    khaoz_status tiles_read = KHAOZ_ERROR_UNSUPPORTED, ground_read = KHAOZ_ERROR_UNSUPPORTED;
    tiles::region_generations generations{};
    tiles::tile_region_products products;
    std::shared_ptr<const chunk_sample_grid> ground;

    void run(const render_batch& batch, hand_over& steps) {
        const auto tile_world = take(batch.tile_lease, tiles_kept),
                   ground_world = take(batch.ground_lease, ground_kept);
        tiles::region_read_refusal refusal{};
        checked = read_region_generations(tile_world, batch.request, generations, refusal);
        steps.taken.count_down();
        steps.leases_ended.wait();

        std::shared_ptr<const version> late;
        late_tiles = acquire_leased_version(batch.tile_lease.token, late);
        late_ground = acquire_leased_version(batch.ground_lease.token, late);
        // Gone only after a hand-over that has failed, and then there is nothing to read.
        if (tiles_kept.expired() || ground_kept.expired())
            return;
        tiles::tile_product_cache tile_cache;
        terrain::chunk_sample_cache ground_cache(batch.chunk.metres_per_origin_cell);
        terrain::chunk_sample_refusal ground_refusal{};
        tiles_read = read_region_products(tile_cache, tile_world, batch.request, products, refusal);
        ground_read = read_chunk_samples(ground_cache, ground_world, batch.chunk, ground, ground_refusal);
        tile_cache.retire(batch.request.region, batch.request.plane, every_channel);
        ground_cache.retire(batch.chunk.origin_cell_x, batch.chunk.origin_cell_z, batch.chunk.resolution);
    }
};

} // namespace

TEST_SUITE("tiles_read") {
    TEST_CASE("AWorkerReadsBothWorldsAfterTheOwnerLetGo") {
        std::optional<test::product_document> tile_owner(std::in_place);
        std::optional<ground_document> ground_owner(std::in_place);
        auto world = channels::keyed_world({home, {1, 0}, {0, 1}});
        auto first = tile_owner->publish(world);
        const auto request = channels::request_of(first.context, home, 1, every_channel);
        channels::slot_values<std::uint64_t> rows{};
        {
            tiles::tile_product_cache cache;
            rows = digests_of(channels::admitted_products(cache, version_lease(first.snapshot), request));
        }
        ground_owner->set_height(3);
        test::RetainedLease ground_lease;
        const auto ground_info = ground_owner->lease();
        ground_lease.token = ground_info.lease;

        // The worlds go on. The leases stay on the versions that they were taken for. The catalog stays selected, so
        // the newer version would admit the same request.
        world.same_catalog = true;
        channels::set_tile(channels::resident(world, home).planes.at(1).heights, 5, std::int16_t{900});
        const auto second = tile_owner->publish(world);
        CHECK(second.context.expected_lineage == first.context.expected_lineage);
        CHECK(second.context.expected_binding == first.context.expected_binding);
        ground_owner->set_height(7);

        const render_batch batch{{first.lease.token, first.snapshot->generation()},
                                 {ground_info.lease, ground_info.generation},
                                 request,
                                 {0, 0, 1, 1}};
        first.snapshot.reset();
        batch_reader read;
        hand_over steps;
        {
            const std::jthread worker([&] { read.run(batch, steps); });
            steps.taken.wait();
            CHECK(first.lease.release() == KHAOZ_OK);
            CHECK(ground_lease.release() == KHAOZ_OK);
            tile_owner.reset();
            ground_owner.reset();
            // Only the worker still holds the two versions.
            CHECK_FALSE(read.tiles_kept.expired());
            CHECK_FALSE(read.ground_kept.expired());
            steps.leases_ended.count_down();
        }

        CHECK(read.checked == KHAOZ_OK);
        CHECK(read.late_tiles == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(read.late_ground == KHAOZ_ERROR_STALE_HANDLE);
        REQUIRE(read.tiles_read == KHAOZ_OK);
        REQUIRE(read.ground_read == KHAOZ_OK);
        // The worker has let go of the versions and of its caches. The rows stay.
        CHECK(read.tiles_kept.expired());
        CHECK(read.ground_kept.expired());
        CHECK(digests_of(read.products) == rows);
        CHECK(generations_of(read.products) == generations_of(read.generations));
        CHECK(std::ranges::count(generations_of(read.products), std::uint64_t{0}) == 0);
        CHECK(std::ranges::count(read.ground->heights(), 3.0F) == 4);
    }
}
