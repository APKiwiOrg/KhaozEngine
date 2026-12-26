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

khaoz_status ask_again(khaoz_worldstore_token token) {
    std::shared_ptr<const version> late;
    return acquire_leased_version(token, late);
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

/// One batch in the queue of the renderer. It owns its versions and names no token.
struct render_batch {
    version_lease tile_world, ground_world;
    region_read_request request;
    chunk_grid_request chunk;
};

struct batch_result {
    khaoz_status tiles_read = KHAOZ_ERROR_UNSUPPORTED, ground_read = KHAOZ_ERROR_UNSUPPORTED;
    tiles::tile_region_products products;
    khaoz_status interiors_read = KHAOZ_ERROR_UNSUPPORTED;
    std::shared_ptr<const tiles::world_interiors> interiors;
    std::shared_ptr<const chunk_sample_grid> ground;
};

/// The work of one worker. The versions and the caches end with it.
void read_batch(render_batch batch, batch_result& result) {
    tiles::tile_product_cache tile_cache;
    terrain::chunk_sample_cache ground_cache(batch.chunk.metres_per_origin_cell);
    tiles::region_read_refusal refusal{};
    terrain::chunk_sample_refusal ground_refusal{};
    result.tiles_read = read_region_products(tile_cache, batch.tile_world, batch.request, result.products, refusal);
    result.interiors_read = read_world_interiors(tile_cache, batch.tile_world,
                                                 {batch.request.expected_lineage, batch.request.expected_binding},
                                                 result.interiors, refusal);
    result.ground_read =
        read_chunk_samples(ground_cache, batch.ground_world, batch.chunk, result.ground, ground_refusal);
    tile_cache.retire(batch.request.region, batch.request.plane, every_channel);
    ground_cache.retire(batch.chunk.origin_cell_x, batch.chunk.origin_cell_z, batch.chunk.resolution);
}

} // namespace

TEST_SUITE("tiles_read") {
    TEST_CASE("AWorkerReadsBothWorldsAfterTheOwnerLetGo") {
        std::optional<test::product_document> tile_owner(std::in_place);
        std::optional<ground_document> ground_owner(std::in_place);
        auto world = channels::keyed_world({home, {1, 0}, {0, 1}});
        auto first = tile_owner->publish(world);
        const auto request = channels::request_of(first.context, home, 1, every_channel);
        channels::slot_values<std::uint64_t> rows{};
        std::uint64_t rooms = 0;
        {
            tiles::tile_product_cache cache;
            const version_lease snapshot(first.snapshot);
            rows = digests_of(channels::admitted_products(cache, snapshot, request));
            rooms = channels::digest_of(*channels::admitted_interiors(cache, snapshot, first.context));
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

        std::weak_ptr<const version> tiles_kept, ground_kept;
        const handed_over tile_world{first.lease.token, first.snapshot->generation()};
        const handed_over ground_world{ground_info.lease, ground_info.generation};
        render_batch queued{take(tile_world, tiles_kept), take(ground_world, ground_kept), request, {0, 0, 1, 1}};
        REQUIRE(queued.tile_world.get());
        REQUIRE(queued.ground_world.get());
        tiles::region_generations generations{};
        tiles::region_read_refusal refusal{};
        REQUIRE(read_region_generations(queued.tile_world, request, generations, refusal) == KHAOZ_OK);
        const auto interiors_generation = channels::admitted_interiors_generation(queued.tile_world, first.context);

        first.snapshot.reset();
        CHECK(first.lease.release() == KHAOZ_OK);
        CHECK(ground_lease.release() == KHAOZ_OK);
        CHECK(ask_again(tile_world.token) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(ask_again(ground_world.token) == KHAOZ_ERROR_STALE_HANDLE);
        tile_owner.reset();
        ground_owner.reset();
        // Only the queue still holds the two versions.
        REQUIRE_FALSE(tiles_kept.expired());
        REQUIRE_FALSE(ground_kept.expired());

        batch_result read;
        std::jthread worker([&read, batch = std::move(queued)]() mutable { read_batch(std::move(batch), read); });
        worker.join();
        REQUIRE(read.tiles_read == KHAOZ_OK);
        REQUIRE(read.interiors_read == KHAOZ_OK);
        REQUIRE(read.ground_read == KHAOZ_OK);
        // The worker has let go of the versions and of its caches. The rows stay.
        CHECK(tiles_kept.expired());
        CHECK(ground_kept.expired());
        CHECK(digests_of(read.products) == rows);
        CHECK(channels::digest_of(*read.interiors) == rooms);
        CHECK(read.interiors->generation == interiors_generation);
        CHECK(generations_of(read.products) == generations_of(generations));
        CHECK(std::ranges::count(generations_of(read.products), std::uint64_t{0}) == 0);
        CHECK(std::ranges::count(read.ground->heights(), 3.0F) == 4);
    }
}
