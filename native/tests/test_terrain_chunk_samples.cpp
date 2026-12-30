#include "common/fp_scope.hpp"
#include "doctest_shared_ptr.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/worlddata/read.hpp"
#include "terrain_chunk_test_sync.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worldstore_test_document.hpp"

#include <array>
#include <atomic>
#include <bit>
#include <cstdlib>
#include <limits>
#include <new>
#include <thread>
#include <utility>

namespace {

thread_local std::size_t scalar_allocations = 0;

} // namespace

void* operator new(std::size_t bytes) {
    ++scalar_allocations;
    auto*& active = khaoz::test::active_allocation_probe;
    if (active && active->bytes == bytes) {
        const auto probe = std::exchange(active, nullptr);
        if (probe->observe)
            probe->observe(probe->context);
    }
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Count C++ allocations in this test executable.
    if (void* memory = std::malloc(bytes == 0 ? 1 : bytes))
        return memory;
    throw std::bad_alloc();
}

void operator delete(void* memory) noexcept {
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Match this test executable's scalar allocation.
    std::free(memory);
}

void operator delete(void* memory, std::size_t) noexcept { ::operator delete(memory); }

namespace khaoz::worlddata::terrain {

struct chunk_sample_cache_test_access {
    explicit chunk_sample_cache_test_access(chunk_sample_cache& cache) noexcept : cache_(cache) {
        cache_.wait_observer_ = []() noexcept {
            if (auto* milestone = test::observed_chunk_read)
                milestone->signal(test::chunk_read_event::joined);
        };
    }

    ~chunk_sample_cache_test_access() { cache_.wait_observer_ = nullptr; }

  private:
    chunk_sample_cache& cache_;
};

} // namespace khaoz::worlddata::terrain

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::terrain;

struct chunk_document : khaoz::test::OwnedWorldDocument {
    chunk_document() { REQUIRE(acquire_document(token, owner) == KHAOZ_OK); }

    void set_flat_height(float height, bool requires_managed_sampling = false) const {
        const khaoz_terrain_biome_band band{-infinity, infinity, height, 0, 0, {}};
        auto config = config_with(std::span{&band, 1});
        config.requires_managed_sampling = requires_managed_sampling ? 1U : 0U;
        REQUIRE(khaoz_terrain_set_config(token, &config) == KHAOZ_OK);
    }

    void set_oracle_config() const {
        const std::array bands{
            khaoz_terrain_biome_band{-infinity, 0, 7, 1.25f, 1, {}},
            khaoz_terrain_biome_band{0, infinity, 11, 2.5f, 0, {}},
            khaoz_terrain_biome_band{-4, 3, 8, .3f, 2, {}},
            khaoz_terrain_biome_band{-2, 4, 13, 1.8f, 3, {}},
            khaoz_terrain_biome_band{2, 8, 9, .4f, 4, {}},
            khaoz_terrain_biome_band{1, 4, 15, .75f, 5, {}},
        };
        const std::array features{
            khaoz_terrain_feature{KHAOZ_TERRAIN_LAKE, {.lake = {.25f, -.5f, 6, 4, .45f, 1.3f}}},
            khaoz_terrain_feature{KHAOZ_TERRAIN_RIDGE, {.ridge = {0, 0, 3, 4, 8, 2.2f, 1, 3.6f}}},
        };
        auto config = config_with(bands);
        config.seed = 73;
        config.biome_blend = 3.25f;
        config.gentle_frequency = .15f;
        config.gentle_amplitude = 1.75f;
        config.detail_frequency = .28f;
        config.detail_octaves = 3;
        config.features = features.data();
        config.feature_count = static_cast<uint32_t>(features.size());
        REQUIRE(khaoz_terrain_set_config(token, &config) == KHAOZ_OK);
    }

    void sculpt(float cell_size, std::span<const khaoz_terrain_sculpt_tile> tiles = {},
                std::span<const khaoz_terrain_tile_coord> removals = {}) const {
        khaoz_terrain_sculpt_patch_desc patch{};
        patch.byte_size = sizeof(patch);
        patch.abi_version = khaoz_native_abi_version();
        patch.cell_size = cell_size;
        patch.upserts = tiles.data();
        patch.upsert_count = static_cast<uint32_t>(tiles.size());
        patch.removals = removals.data();
        patch.removal_count = static_cast<uint32_t>(removals.size());
        REQUIRE(khaoz_terrain_patch_sculpt(token, &patch) == KHAOZ_OK);
    }

    std::shared_ptr<document> owner;

  private:
    static khaoz_terrain_config_desc config_with(std::span<const khaoz_terrain_biome_band> bands) {
        khaoz_terrain_config_desc config{};
        config.byte_size = sizeof(config);
        config.abi_version = khaoz_native_abi_version();
        config.bands = bands.data();
        config.band_count = static_cast<uint32_t>(bands.size());
        return config;
    }

    static constexpr auto infinity = std::numeric_limits<float>::infinity();
};

khaoz_terrain_sculpt_tile tile_at(khaoz_terrain_tile_coord key, std::size_t index, float delta) {
    khaoz_terrain_sculpt_tile tile{};
    tile.tile_x = key.tile_x;
    tile.tile_z = key.tile_z;
    tile.deltas[index] = delta;
    return tile;
}

std::shared_ptr<const chunk_sample_grid> read_grid(chunk_sample_cache& cache, const version_lease& snapshot,
                                                   chunk_grid_request request) {
    chunk_sample_refusal refusal{};
    std::shared_ptr<const chunk_sample_grid> grid;
    REQUIRE(read_chunk_samples(cache, snapshot, request, grid, refusal) == KHAOZ_OK);
    REQUIRE(grid.get() != nullptr);
    return grid;
}

using khaoz::test::active_allocation_probe;
using khaoz::test::allocation_probe;
using khaoz::test::chunk_build_gate;
using khaoz::test::chunk_read;
using khaoz::test::chunk_read_event;
using khaoz::test::observed_chunk_reader;
using khaoz::test::release_chunk_build_on_exit;

constexpr chunk_grid_request gated_request{0, 0, 32, 15};
constexpr auto gated_columns = std::size_t{gated_request.resolution} + 1;
constexpr auto gated_sample_count = gated_columns * gated_columns;
constexpr std::size_t grid_height_bytes = gated_sample_count * sizeof(float);

struct parked_chunk_build {
    observed_chunk_reader reader{};
    chunk_build_gate gate{};
    std::atomic<int> builds{0};
    bool fail = false;

    void run(chunk_sample_cache& cache, const version_lease& snapshot) noexcept {
        allocation_probe probe{grid_height_bytes,
                               [](void* context) {
                                   auto& parked = *static_cast<parked_chunk_build*>(context);
                                   ++parked.builds;
                                   parked.reader.milestone.signal(chunk_read_event::height_reserve);
                                   parked.gate.wait();
                                   if (parked.fail)
                                       throw std::bad_alloc{};
                               },
                               this};
        reader.run(cache, snapshot, gated_request, &probe);
    }
};

struct overlapping_chunk_reads {
    chunk_read origin;
    chunk_read contender;
    chunk_read later;
};

struct overlap_snapshots {
    const version_lease& origin;
    const version_lease* later = nullptr;
};

overlapping_chunk_reads read_overlapping_chunks(chunk_sample_cache& cache, overlap_snapshots snapshots, bool fail) {
    parked_chunk_build parked{.fail = fail};
    observed_chunk_reader contender;
    observed_chunk_reader independent;
    observed_chunk_reader later;
    const chunk_sample_cache_test_access observe_wait(cache);
    std::jthread builder;
    std::jthread waiter;
    std::jthread different_key;
    std::jthread different_snapshot;
    const release_chunk_build_on_exit release{parked.gate};

    builder = std::jthread([&] { parked.run(cache, snapshots.origin); });
    REQUIRE(parked.reader.milestone.wait() == chunk_read_event::height_reserve);

    waiter = std::jthread([&] {
        allocation_probe probe{grid_height_bytes,
                               [](void* context) {
                                   ++*static_cast<std::atomic<int>*>(context);
                                   khaoz::test::observed_chunk_read->signal(chunk_read_event::height_reserve);
                               },
                               &parked.builds};
        contender.run(cache, snapshots.origin, gated_request, &probe);
    });
    CHECK(contender.milestone.wait() == chunk_read_event::joined);

    different_key = std::jthread([&] { independent.run(cache, snapshots.origin, {1, 0, 32, 3}); });
    CHECK(independent.milestone.wait() == chunk_read_event::returned);
    if (snapshots.later) {
        different_snapshot = std::jthread([&] { later.run(cache, *snapshots.later, gated_request); });
        CHECK(later.milestone.wait() == chunk_read_event::returned);
    }

    parked.gate.open();
    builder.join();
    waiter.join();
    different_key.join();
    if (different_snapshot.joinable())
        different_snapshot.join();
    REQUIRE(independent.result.status == KHAOZ_OK);
    REQUIRE(independent.result.grid);
    CHECK(independent.result.grid->heights().front() == 11);
    CHECK(parked.builds.load() == 1);
    return {std::move(parked.reader.result), std::move(contender.result), std::move(later.result)};
}

auto bits(float value) { return std::bit_cast<uint32_t>(value); }

struct oracle_sample {
    uint32_t height;
    std::array<uint32_t, 3> normal;
    std::array<uint32_t, 6> weights;
    uint8_t dominant;

    bool operator==(const oracle_sample&) const = default;
};

oracle_sample sample_bits(const chunk_sample_grid& grid, std::size_t index) {
    const auto normal = grid.normals()[index];
    const auto& weights = grid.weights()[index];
    return {bits(grid.heights()[index]),
            {bits(normal.x), bits(normal.y), bits(normal.z)},
            {bits(weights.shares[0]), bits(weights.shares[1]), bits(weights.shares[2]), bits(weights.shares[3]),
             bits(weights.shares[4]), bits(weights.shares[5])},
            weights.dominant};
}

void require_grid_size(const chunk_sample_grid& grid, std::size_t count) {
    REQUIRE(grid.heights().size() == count);
    REQUIRE(grid.normals().size() == count);
    REQUIRE(grid.weights().size() == count);
}

void check_request(chunk_grid_request actual, chunk_grid_request expected) {
    CHECK(actual.origin_cell_x == expected.origin_cell_x);
    CHECK(actual.origin_cell_z == expected.origin_cell_z);
    CHECK(bits(actual.metres_per_origin_cell) == bits(expected.metres_per_origin_cell));
    CHECK(actual.resolution == expected.resolution);
}

constexpr std::array managed_chunk_rows{
    oracle_sample{0x41584f78u,
                  {0xbdcaa529u, 0x3f524d3cu, 0x3f0fc31bu},
                  {0x3a5294e4u, 0x3f02864eu, 0x3eb7a540u, 0x3e05c9afu, 0x00000000u, 0x00000000u},
                  1},
    oracle_sample{0x415840dcu,
                  {0x3ec1b1d8u, 0x3f4b2b2bu, 0xbef3f5b8u},
                  {0x3a5294e4u, 0x3f02864eu, 0x3eb7a540u, 0x3e05c9afu, 0x00000000u, 0x00000000u},
                  1},
    oracle_sample{0x41397cc4u,
                  {0x3f6cf3ecu, 0x3ebc619bu, 0xbdb5fc7eu},
                  {0x3a5294e4u, 0x3f02864eu, 0x3eb7a540u, 0x3e05c9afu, 0x00000000u, 0x00000000u},
                  1},
    oracle_sample{0x41492382u,
                  {0xbf38a037u, 0x3f1f71d6u, 0x3e9b4381u},
                  {0x3d85c711u, 0x3ea3f3c6u, 0x3ebd2987u, 0x3e6e21e7u, 0x00000000u, 0x3c4bff4eu},
                  2},
    oracle_sample{0x4153a8ceu,
                  {0x3f06258fu, 0x3e874657u, 0x3f4f4834u},
                  {0x3d85c711u, 0x3ea3f3c6u, 0x3ebd2987u, 0x3e6e21e7u, 0x00000000u, 0x3c4bff4eu},
                  2},
    oracle_sample{0x41012368u,
                  {0x3f352fd1u, 0x3e81c4c8u, 0x3f28cfc8u},
                  {0x3d85c711u, 0x3ea3f3c6u, 0x3ebd2987u, 0x3e6e21e7u, 0x00000000u, 0x3c4bff4eu},
                  2},
    oracle_sample{0x41271eacu,
                  {0x3ec9d10au, 0x3eaab9c0u, 0x3f5b3dbfu},
                  {0x3e1c785du, 0x3e1c785du, 0x3e9bcb28u, 0x3e8d5600u, 0x3cf225d2u, 0x3dad107fu},
                  2},
    oracle_sample{0x40fb1f53u,
                  {0x3f13b6b2u, 0x3f2201b0u, 0x3f042d1cu},
                  {0x3e1c785du, 0x3e1c785du, 0x3e9bcb28u, 0x3e8d5600u, 0x3cf225d2u, 0x3dad107fu},
                  2},
    oracle_sample{0x40fa8c58u,
                  {0x3d9289e7u, 0x3f4a64abu, 0xbf1baf10u},
                  {0x3e1c785du, 0x3e1c785du, 0x3e9bcb28u, 0x3e8d5600u, 0x3cf225d2u, 0x3dad107fu},
                  2},
    oracle_sample{0x40fa8c58u,
                  {0x3d9289e7u, 0x3f4a64abu, 0xbf1baf10u},
                  {0x3e1c785du, 0x3e1c785du, 0x3e9bcb28u, 0x3e8d5600u, 0x3cf225d2u, 0x3dad107fu},
                  2},
    oracle_sample{0x40eedc84u,
                  {0x3e3c6a86u, 0x3f4b7a44u, 0xbf1408b6u},
                  {0x3e1c785du, 0x3e1c785du, 0x3e9bcb28u, 0x3e8d5600u, 0x3cf225d2u, 0x3dad107fu},
                  2},
    oracle_sample{0x40e3c252u,
                  {0x3ef58beau, 0x3f3a6082u, 0xbefacf3cu},
                  {0x3e1c785du, 0x3e1c785du, 0x3e9bcb28u, 0x3e8d5600u, 0x3cf225d2u, 0x3dad107fu},
                  2},
    oracle_sample{0x40dd6af6u,
                  {0xbe861748u, 0x3f4a3ba9u, 0xbf0deccdu},
                  {0x3e1c785du, 0x3e1c785du, 0x3e9bcb28u, 0x3e8d5600u, 0x3cf225d2u, 0x3dad107fu},
                  2},
    oracle_sample{0x4106086cu,
                  {0x3e233da7u, 0x3f7c13bbu, 0x3d90d10eu},
                  {0x3e4b5b38u, 0x3d961a5du, 0x3e7a22aau, 0x3e89fb77u, 0x3d9ddba9u, 0x3e0c902bu},
                  3},
    oracle_sample{0x40f920f4u,
                  {0x3eec7e9bu, 0x3f630d9eu, 0x3b28e771u},
                  {0x3e4b5b38u, 0x3d961a5du, 0x3e7a22aau, 0x3e89fb77u, 0x3d9ddba9u, 0x3e0c902bu},
                  3},
    oracle_sample{0x40ee91deu,
                  {0x3e7be91fu, 0x3f6383b1u, 0xbec60f80u},
                  {0x3e4b5b38u, 0x3d961a5du, 0x3e7a22aau, 0x3e89fb77u, 0x3d9ddba9u, 0x3e0c902bu},
                  3},
    oracle_sample{0x40eda756u,
                  {0xbe70c13cu, 0x3f22e0b2u, 0xbf3c1b57u},
                  {0x3e4b5b38u, 0x3d961a5du, 0x3e7a22aau, 0x3e89fb77u, 0x3d9ddba9u, 0x3e0c902bu},
                  3},
    oracle_sample{0x4100676au,
                  {0x3cfd3d1du, 0x3f7fa038u, 0xbd3592f7u},
                  {0x3e776af9u, 0x3cbd7808u, 0x3e40562du, 0x3e723c84u, 0x3e0bb890u, 0x3e329ac7u},
                  0},
    oracle_sample{0x40f2c37cu,
                  {0x3df6fd38u, 0x3f7d9213u, 0x3d86ffe4u},
                  {0x3e776af9u, 0x3cbd7808u, 0x3e40562du, 0x3e723c84u, 0x3e0bb890u, 0x3e329ac7u},
                  0},
    oracle_sample{0x410093f3u,
                  {0xbee2c20eu, 0x3ebe0968u, 0xbf50eeabu},
                  {0x3e776af9u, 0x3cbd7808u, 0x3e40562du, 0x3e723c84u, 0x3e0bb890u, 0x3e329ac7u},
                  0},
    oracle_sample{0x412fad20u,
                  {0xbf0828a9u, 0x3e190a17u, 0xbf556271u},
                  {0x3e776af9u, 0x3cbd7808u, 0x3e40562du, 0x3e723c84u, 0x3e0bb890u, 0x3e329ac7u},
                  0},
    oracle_sample{0x41064957u,
                  {0x3d8d0069u, 0x3f69bbf4u, 0xbecdd9eeu},
                  {0x3e8f4903u, 0x39e72a16u, 0x3e08e3b4u, 0x3e499971u, 0x3e559693u, 0x3e38e6acu},
                  0},
    oracle_sample{0x4109b2c9u,
                  {0xbf0e0eb6u, 0x3e89bc5fu, 0xbf4986c2u},
                  {0x3e8f4903u, 0x39e72a16u, 0x3e08e3b4u, 0x3e499971u, 0x3e559693u, 0x3e38e6acu},
                  0},
    oracle_sample{0x414e4a66u,
                  {0xbf2be7b3u, 0x3e0a6d54u, 0xbf3a8346u},
                  {0x3e8f4903u, 0x39e72a16u, 0x3e08e3b4u, 0x3e499971u, 0x3e559693u, 0x3e38e6acu},
                  0},
    oracle_sample{0x4188c7f2u,
                  {0xbedb2235u, 0x3e5f5ab0u, 0xbf60875du},
                  {0x3e8f4903u, 0x39e72a16u, 0x3e08e3b4u, 0x3e499971u, 0x3e559693u, 0x3e38e6acu},
                  0},
    oracle_sample{0x40e778e8u,
                  {0x80000000u, 0x3f800000u, 0x80000000u},
                  {0x00000000u, 0x3f800000u, 0x00000000u, 0x00000000u, 0x00000000u, 0x00000000u},
                  1},
    oracle_sample{0x40e778e8u,
                  {0x80000000u, 0x3f800000u, 0x80000000u},
                  {0x00000000u, 0x3f800000u, 0x00000000u, 0x00000000u, 0x00000000u, 0x00000000u},
                  1},
    oracle_sample{0x40f43175u,
                  {0x80000000u, 0x3f800000u, 0x80000000u},
                  {0x00000000u, 0x3f800000u, 0x00000000u, 0x00000000u, 0x00000000u, 0x00000000u},
                  1},
    oracle_sample{0x40e778e8u,
                  {0x80000000u, 0x3f800000u, 0x80000000u},
                  {0x00000000u, 0x3f800000u, 0x00000000u, 0x00000000u, 0x00000000u, 0x00000000u},
                  1},
    oracle_sample{0x40e778e8u,
                  {0x80000000u, 0x3f800000u, 0x80000000u},
                  {0x00000000u, 0x3f800000u, 0x00000000u, 0x00000000u, 0x00000000u, 0x00000000u},
                  1},
    oracle_sample{0x40f43175u,
                  {0x80000000u, 0x3f800000u, 0x80000000u},
                  {0x00000000u, 0x3f800000u, 0x00000000u, 0x00000000u, 0x00000000u, 0x00000000u},
                  1},
    oracle_sample{0x4109789au,
                  {0x80000000u, 0x3f800000u, 0x80000000u},
                  {0x00000000u, 0x3f800000u, 0x00000000u, 0x00000000u, 0x00000000u, 0x00000000u},
                  1},
    oracle_sample{0x4109789au,
                  {0x80000000u, 0x3f800000u, 0x80000000u},
                  {0x00000000u, 0x3f800000u, 0x00000000u, 0x00000000u, 0x00000000u, 0x00000000u},
                  1},
    oracle_sample{0x40f71f45u,
                  {0x80000000u, 0x3f800000u, 0x80000000u},
                  {0x00000000u, 0x3f800000u, 0x00000000u, 0x00000000u, 0x00000000u, 0x00000000u},
                  1},
};

struct lifetime_probe final : block {
    std::shared_ptr<const int> witness;
};

} // namespace

TEST_SUITE("terrain_chunk_samples") {
    TEST_CASE("ChunkGridMatchesScalarSamples") {
        const chunk_document doc;
        doc.set_oracle_config();
        const auto snapshot = doc.owner->lease_current();
        constexpr float scale = 4;
        constexpr uint32_t resolution = 4;
        constexpr std::size_t cols = std::size_t{resolution} + 1;
        chunk_sample_cache cache(scale);
        const auto left = read_grid(cache, snapshot, {-1, 0, scale, resolution});
        const auto right = read_grid(cache, snapshot, {0, 0, scale, resolution});
        const auto far = read_grid(cache, snapshot, {16777217, -16777217, scale, resolution});
        constexpr uint32_t channels =
            static_cast<uint32_t>(KHAOZ_TERRAIN_HEIGHT) | KHAOZ_TERRAIN_NORMAL | KHAOZ_TERRAIN_WEIGHTS;
        for (const auto* grid : {left.get(), right.get(), far.get()}) {
            require_grid_size(*grid, cols * cols);
            const auto request = grid->grid();
            for (uint32_t row = 0; row < cols; ++row) {
                for (uint32_t column = 0; column < cols; ++column) {
                    const auto x = static_cast<float>(request.origin_cell_x) * scale +
                                   (static_cast<float>(column) / resolution) * scale;
                    const auto z = static_cast<float>(request.origin_cell_z) * scale +
                                   (static_cast<float>(row) / resolution) * scale;
                    khaoz_terrain_field_sample scalar{};
                    REQUIRE(khaoz_terrain_sample_field(doc.token, x, z, channels, &scalar) == KHAOZ_OK);
                    const auto actual = sample_bits(*grid, row * cols + column);
                    CHECK(actual.height == bits(scalar.height));
                    CHECK(actual.normal ==
                          std::array{bits(scalar.normal.x), bits(scalar.normal.y), bits(scalar.normal.z)});
                    CHECK(actual.dominant == scalar.weights.dominant);
                    for (std::size_t i = 0; i < actual.weights.size(); ++i)
                        CHECK(actual.weights[i] == bits(scalar.weights.shares[i]));
                }
            }
        }
        for (uint32_t row = 0; row < cols; ++row)
            CHECK((sample_bits(*left, row * cols + resolution) == sample_bits(*right, row * cols)));
    }

    TEST_CASE("ChunkTracksNeighbourTombstones") {
        const chunk_document doc;
        doc.set_flat_height(3);
        const auto distant = tile_at({99, 0}, 0, 10);
        doc.sculpt(1, std::span{&distant, 1});
        chunk_sample_cache cache(.75f);
        constexpr chunk_grid_request request{40, 0, .75f, 1};
        const auto base = doc.owner->lease_current();
        const auto original = read_grid(cache, base, request);
        require_grid_size(*original, 4);

        const auto neighbour_tile = tile_at({1, 0}, 0, 12);
        doc.sculpt(1, std::span{&neighbour_tile, 1});
        const auto inserted = doc.owner->lease_current();
        const auto with_tap = read_grid(cache, inserted, request);
        require_grid_size(*with_tap, 4);
        CHECK(with_tap->generation() == inserted->generation());
        CHECK(with_tap->generation() > original->generation());
        CHECK(with_tap->heights()[1] == original->heights()[1]);
        CHECK(with_tap->normals()[1].x < 0);

        const auto elsewhere = tile_at({99, 0}, 0, 20);
        doc.sculpt(1, std::span{&elsewhere, 1});
        CHECK(read_grid(cache, doc.owner->lease_current(), request).get() == with_tap.get());

        constexpr khaoz_terrain_tile_coord removed{1, 0};
        doc.sculpt(1, {}, std::span{&removed, 1});
        const auto tombstone = doc.owner->lease_current();
        const auto without_tap = read_grid(cache, tombstone, request);
        REQUIRE(without_tap->normals().size() == 4);
        CHECK(without_tap->generation() == tombstone->generation());
        CHECK(without_tap->generation() > with_tap->generation());
        CHECK(bits(without_tap->normals()[1].x) == bits(original->normals()[1].x));
        CHECK(read_grid(cache, inserted, request).get() == with_tap.get());
    }

    TEST_CASE("ChunkTracksSculptCellSize") {
        const chunk_document doc;
        doc.set_flat_height(3);
        const auto local = tile_at({1, 0}, 28, 5);
        doc.sculpt(1, std::span{&local, 1});
        chunk_sample_cache cache(.75f);
        constexpr chunk_grid_request request{40, 0, .75f, 1};
        const auto old = read_grid(cache, doc.owner->lease_current(), request);
        REQUIRE(old->heights().size() == 4);
        CHECK(old->heights()[0] == 3);

        doc.sculpt(.5f);
        const auto changed = doc.owner->lease_current();
        const auto resized = read_grid(cache, changed, request);
        REQUIRE(resized->heights().size() == 4);
        CHECK(resized->generation() == changed->generation());
        CHECK(resized->heights()[0] == 8);

        const auto unused = tile_at({0, 0}, 30, 25);
        doc.sculpt(.5f, std::span{&unused, 1});
        CHECK(read_grid(cache, doc.owner->lease_current(), request).get() == resized.get());
    }

    TEST_CASE("WarmChunkReadDoesNotAllocate") {
        const chunk_document doc;
        doc.set_flat_height(4);
        const auto local = tile_at({0, 0}, 0, 5);
        doc.sculpt(1, std::span{&local, 1});
        const auto snapshot = doc.owner->lease_current();
        chunk_sample_cache cache(6);
        constexpr chunk_grid_request request{0, 0, 6, 3};
        const auto first = read_grid(cache, snapshot, request);
        const auto later = doc.owner->publish();

        chunk_sample_refusal refusal{};
        std::shared_ptr<const chunk_sample_grid> second;
        const auto before = scalar_allocations;
        const auto status = read_chunk_samples(cache, later, request, second, refusal);
        const auto allocations = scalar_allocations - before;

        CHECK(status == KHAOZ_OK);
        CHECK(second.get() == first.get());
        CHECK(allocations == 0);
    }

    TEST_CASE("ChunkProductOutlivesItsSnapshot") {
        chunk_sample_cache cache(1);
        std::shared_ptr<const chunk_sample_grid> held;
        std::weak_ptr<const int> version_witness;
        std::span<const float> heights;
        std::span<const vec3> normals;
        std::span<const biome_weights> weights;
        {
            const chunk_document doc;
            doc.set_flat_height(3);
            auto& probe = doc.owner->draft<lifetime_probe>({99, 0, 0, 0, 0}, change_cause::edit);
            probe.witness = std::make_shared<const int>(1);
            version_witness = probe.witness;
            const auto snapshot = doc.owner->publish();
            held = read_grid(cache, snapshot, {0, 0, 1, 1});
            require_grid_size(*held, 4);
            heights = held->heights();
            normals = held->normals();
            weights = held->weights();
            cache.retire(0, 0, 1);
            const auto rebuilt = read_grid(cache, snapshot, {0, 0, 1, 1});
            CHECK(rebuilt.get() != held.get());
            CHECK(rebuilt->generation() == held->generation());
            cache.retire(0, 0, 1);
        }
        CHECK(version_witness.expired());
        CHECK(heights[3] == 3);
        CHECK(normals[3].y == 1);
        CHECK(weights[3].shares[0] == 1);
    }

    TEST_CASE("ChunkGridMatchesManagedChunkBuilder") {
        const chunk_document doc;
        doc.set_oracle_config();
        const std::array sculpt{tile_at({-1, -1}, 1023, 1), tile_at({0, 0}, 33, 2)};
        doc.sculpt(.5f, sculpt);
        const auto snapshot = doc.owner->lease_current();
        constexpr float scale = 3.1f;
        chunk_sample_cache cache(scale);
        constexpr std::array requests{chunk_grid_request{-1, -1, scale, 2}, chunk_grid_request{0, 0, scale, 3},
                                      chunk_grid_request{16777217, -16777217, scale, 2}};
        std::size_t offset = 0;
        for (const auto request : requests) {
            khaoz_status status = KHAOZ_ERROR_INTERNAL;
            chunk_sample_refusal refusal{};
            std::shared_ptr<const chunk_sample_grid> grid;
            int rounding = 0;
            {
                const khaoz::test::RestoreFpEnvironment restore;
                khaoz::test::set_upward_with_flush();
                status = read_chunk_samples(cache, snapshot, request, grid, refusal);
                rounding = std::fegetround();
            }
            REQUIRE(status == KHAOZ_OK);
            REQUIRE(grid.get() != nullptr);
            CHECK(rounding == FE_UPWARD);
            check_request(grid->grid(), request);
            const auto cols = std::size_t{request.resolution} + 1;
            require_grid_size(*grid, cols * cols);
            REQUIRE(offset + cols * cols <= managed_chunk_rows.size());
            for (std::size_t i = 0; i < cols * cols; ++i) {
                CAPTURE(offset + i);
                const auto& expected = managed_chunk_rows[offset + i];
                const auto actual = sample_bits(*grid, i);
                CHECK(actual.height == expected.height);
                CHECK(actual.normal == expected.normal);
                CHECK(actual.weights == expected.weights);
                CHECK(actual.dominant == expected.dominant);
            }
            offset += cols * cols;
        }
        CHECK(offset == managed_chunk_rows.size());
    }

    TEST_CASE("ChunkTracksConfigOnlyChanges") {
        const chunk_document doc;
        doc.set_flat_height(3);
        chunk_sample_cache cache(1);
        constexpr chunk_grid_request request{0, 0, 1, 1};
        const auto original = read_grid(cache, doc.owner->lease_current(), request);
        CHECK(original->heights().front() == 3);

        doc.set_flat_height(7);
        const auto updated = read_grid(cache, doc.owner->lease_current(), request);
        CHECK(updated->heights().front() == 7);
        CHECK(updated->generation() > original->generation());
    }

    TEST_CASE("ConcurrentChunkReadsShareOneBuild") {
        const chunk_document doc;
        doc.set_flat_height(3);
        const std::array sculpt{tile_at({0, 0}, 0, 2), tile_at({1, 0}, 0, 8), tile_at({0, 1}, 0, 13)};
        doc.sculpt(1, sculpt);
        const auto snapshot = doc.owner->lease_current();
        chunk_sample_cache cache(32);
        doc.set_flat_height(7);
        const auto later_snapshot = doc.owner->lease_current();
        const auto [origin, contender, later] = read_overlapping_chunks(cache, {snapshot, &later_snapshot}, false);
        REQUIRE(later.status == KHAOZ_OK);
        REQUIRE(later.grid);
        CHECK(later.grid->heights().front() == 9);
        CHECK(later.grid->generation() == later_snapshot->generation());

        REQUIRE(origin.status == KHAOZ_OK);
        CHECK(contender.status == KHAOZ_OK);
        REQUIRE(origin.grid);
        CHECK(contender.grid == origin.grid);
        check_request(origin.grid->grid(), gated_request);
        require_grid_size(*origin.grid, gated_sample_count);
        CHECK(origin.grid->heights().front() == 5);
        CHECK(origin.grid->heights().back() == 3);

        const auto finer = read_grid(cache, snapshot, {0, 0, 32, 4});
        const auto next_row = read_grid(cache, snapshot, {0, 1, 32, 3});
        require_grid_size(*finer, 25);
        CHECK(next_row->heights().front() == 16);
    }

    TEST_CASE("FailedChunkBuildReachesWaiterAndCanRetry") {
        const chunk_document doc;
        doc.set_flat_height(3);
        const auto tile = tile_at({1, 0}, 0, 8);
        doc.sculpt(1, std::span{&tile, 1});
        const auto snapshot = doc.owner->lease_current();
        chunk_sample_cache cache(32);
        const auto reads = read_overlapping_chunks(cache, {snapshot}, true);
        const auto& origin = reads.origin;
        const auto& contender = reads.contender;

        CHECK(origin.status == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK(contender.status == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK_FALSE(origin.grid);
        CHECK_FALSE(contender.grid);
        CHECK(read_grid(cache, snapshot, gated_request)->heights().front() == 3);
    }

    TEST_CASE("RetiringAnInFlightChunkLeavesItsReplacementCached") {
        const chunk_document doc;
        doc.set_flat_height(3);
        const auto snapshot = doc.owner->lease_current();
        chunk_sample_cache cache(32);
        parked_chunk_build parked;
        observed_chunk_reader replacement;
        const chunk_sample_cache_test_access observe_wait(cache);
        std::jthread builder;
        std::jthread reader;
        const release_chunk_build_on_exit release{parked.gate};
        builder = std::jthread([&] { parked.run(cache, snapshot); });

        REQUIRE(parked.reader.milestone.wait() == chunk_read_event::height_reserve);
        cache.retire(gated_request.origin_cell_x, gated_request.origin_cell_z, gated_request.resolution);
        reader = std::jthread([&] { replacement.run(cache, snapshot, gated_request); });
        CHECK(replacement.milestone.wait() == chunk_read_event::returned);
        parked.gate.open();
        builder.join();
        reader.join();

        const auto& retired = parked.reader.result;
        REQUIRE(retired.status == KHAOZ_OK);
        REQUIRE(retired.grid);
        REQUIRE(replacement.result.status == KHAOZ_OK);
        REQUIRE(replacement.result.grid);
        CHECK(retired.grid != replacement.result.grid);
        CHECK(retired.grid->heights().front() == replacement.result.grid->heights().front());
        CHECK(read_grid(cache, snapshot, gated_request) == replacement.result.grid);
    }

    TEST_CASE("ChunkReadRefusesSameThreadReentry") {
        const chunk_document doc;
        doc.set_flat_height(3);
        const auto snapshot = doc.owner->lease_current();
        chunk_sample_cache cache(32);
        struct nested_read {
            chunk_sample_cache& cache;
            const version_lease& snapshot;
            chunk_read result;
        } nested{cache, snapshot, {}};
        const auto reenter = [](void* context) {
            auto& request = *static_cast<nested_read*>(context);
            request.result.run(request.cache, request.snapshot, gated_request);
        };
        allocation_probe height_reserve{grid_height_bytes, reenter, &nested};
        active_allocation_probe = &height_reserve;
        chunk_read outer;
        outer.run(cache, snapshot, gated_request);
        active_allocation_probe = nullptr;

        CHECK(nested.result.status == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(nested.result.refusal.reason == chunk_sample_refusal_reason::ReentrantRead);
        check_request(nested.result.refusal.request, gated_request);
        CHECK_FALSE(nested.result.grid);
        REQUIRE(outer.status == KHAOZ_OK);
        REQUIRE(outer.grid);
        CHECK(outer.grid->heights().front() == 3);
    }

    TEST_CASE("ChunkReadRefusalIdentifiesRequest") {
        const chunk_document doc;
        const auto empty = doc.owner->lease_current();
        doc.set_flat_height(4);
        const auto configured = doc.owner->lease_current();
        doc.set_flat_height(4, true);
        khaoz::test::RetainedLease token;
        khaoz_worldstore_lease_info info{};
        REQUIRE(khaoz_worldstore_lease_current(doc.token, &info) == KHAOZ_OK);
        token.token = info.lease;
        std::shared_ptr<const version> retained;
        REQUIRE(acquire_leased_version(token.token, retained) == KHAOZ_OK);
        const version_lease partial(std::move(retained));
        REQUIRE(token.release() == KHAOZ_OK);
        doc.set_flat_height(5);
        const auto repaired = doc.owner->lease_current();
        chunk_sample_cache cache(6);
        constexpr chunk_grid_request request{-7, 2, 6, 1};
        CHECK(read_grid(cache, configured, request)->heights().front() == 4);
        CHECK(read_grid(cache, repaired, request)->heights().front() == 5);
        struct refusal_case {
            chunk_grid_request request;
            const version_lease& snapshot;
            chunk_sample_refusal_reason reason;
        };
        constexpr auto max_resolution = std::numeric_limits<uint32_t>::max();
        const std::array cases{
            refusal_case{{-7, 2, 4, 1}, configured, chunk_sample_refusal_reason::InvalidScale},
            refusal_case{{-7, 2, std::numeric_limits<float>::infinity(), 1},
                         configured,
                         chunk_sample_refusal_reason::InvalidScale},
            refusal_case{{-7, 2, 6, 0}, configured, chunk_sample_refusal_reason::InvalidResolution},
            refusal_case{{-7, 2, 6, max_resolution}, configured, chunk_sample_refusal_reason::InvalidResolution},
            refusal_case{request, empty, chunk_sample_refusal_reason::MissingConfig},
            refusal_case{request, partial, chunk_sample_refusal_reason::RequiresManagedSampling},
        };
        for (const auto& row : cases) {
            chunk_sample_refusal refusal{};
            std::shared_ptr<const chunk_sample_grid> result;
            CHECK(read_chunk_samples(cache, row.snapshot, row.request, result, refusal) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(result.get() == nullptr);
            check_request(refusal.request, row.request);
            CHECK(refusal.reason == row.reason);
        }
    }

    TEST_CASE("ChunkCacheRejectsOtherDocumentLineages") {
        const chunk_document first;
        first.set_flat_height(3);
        const chunk_document second;
        second.set_flat_height(5);
        chunk_sample_cache cache(1);
        constexpr chunk_grid_request request{0, 0, 1, 1};
        const auto product = read_grid(cache, first.owner->lease_current(), request);
        cache.retire(0, 0, 1);

        chunk_sample_refusal refusal{};
        std::shared_ptr<const chunk_sample_grid> other;
        CHECK(read_chunk_samples(cache, second.owner->lease_current(), request, other, refusal) ==
              KHAOZ_ERROR_WRONG_OWNER);
        CHECK(other.get() == nullptr);
        REQUIRE(product->heights().size() == 4);
        CHECK(product->heights().front() == 3);
    }
}
