#include "worlddata/tiles/ground_mesh.hpp"

#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_inventory.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_outcome_rows.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <optional>
#include <ostream>
#include <span>
#include <string_view>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {
namespace {

void mesh_rows(const fp::FpScope& scope, const version& world, row_reader& input, manifest_frame& rows) {
    const auto rx = integer(input), rz = integer(input), plane = integer(input);
    product_outcome outcome;
    const auto mesh = build_ground_mesh(scope, world, {rx, rz}, plane, outcome);
    if (add_failure(rows, outcome))
        return;
    rows.number(1, field_type::u32, std::optional(static_cast<std::uint32_t>(mesh.positions.size())));
    rows.number(2, field_type::u32, std::optional(static_cast<std::uint32_t>(mesh.indices.size())));
    for (const auto& at : mesh.positions) {
        rows.number(3, field_type::f32, std::optional(at.x));
        rows.number(4, field_type::f32, std::optional(at.y));
        rows.number(5, field_type::f32, std::optional(at.z));
    }
    for (const auto index : mesh.indices)
        rows.signed_word(6, index);
}

} // namespace

void replay_mesh(const tile_command& step, row_sink& sink) {
    row_reader input(step.input.payload);
    REQUIRE(input.word() == 4);
    REQUIRE(inventory_member(step.entry, "operation").string() == "build-mesh");
    replay_worlds(step, input, {ground_world_bytes, read_ground_world, mesh_rows}, sink);
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::all_zero;

constexpr std::size_t tile_count = 4096;
constexpr float metres_per_tile = 1.3F;

constexpr std::size_t tile_index(std::size_t x, std::size_t z) { return z * 64 + x; }

/// Soil on the listed tiles, void elsewhere and no other layer.
region_block soil_at(region_coord coord, const std::vector<std::size_t>& tiles) {
    auto body = test::empty_region(coord);
    auto& underlay = body.planes.front().underlay.emplace(tile_count, std::uint16_t{0});
    for (const auto tile : tiles)
        underlay.at(tile) = 9;
    return body;
}

/// A drawn tile and the labels of its triangles, three digits each.
struct drawn_tile {
    std::int32_t x, z;
    std::string_view labels;
};

using position_words = std::array<std::uint32_t, 3>;

template <class Position> position_words raw_position(const Position& at) {
    return {std::bit_cast<std::uint32_t>(at.x), std::bit_cast<std::uint32_t>(at.y), std::bit_cast<std::uint32_t>(at.z)};
}

template <class Position> std::vector<position_words> raw_positions(const std::vector<Position>& positions) {
    std::vector<position_words> words;
    words.reserve(positions.size());
    for (const auto& at : positions)
        words.push_back(raw_position(at));
    return words;
}

/// The vertices of tiles whose corners are all 25 cm high, from the region's southwest corner.
std::vector<position_words> flat_positions(std::span<const drawn_tile> tiles) {
    struct edge {
        std::int32_t x0, z0, x1, z1;
    };
    constexpr std::array<edge, 8> ends{{{0, 0, 0, 0},
                                        {1, 0, 1, 0},
                                        {0, 1, 0, 1},
                                        {1, 1, 1, 1},
                                        {0, 0, 1, 0},
                                        {1, 0, 1, 1},
                                        {0, 1, 1, 1},
                                        {0, 0, 0, 1}}};
    const auto metres = [](std::int32_t from, std::int32_t to) {
        return (static_cast<float>(from) * metres_per_tile + static_cast<float>(to) * metres_per_tile) * 0.5F;
    };
    std::vector<position_words> positions;
    for (const auto& [x, z, labels] : tiles)
        for (const char label : labels) {
            const auto& [x0, z0, x1, z1] = ends.at(static_cast<std::size_t>(label - '0'));
            positions.push_back(raw_position(vec3{metres(x + x0, x + x1), 0.25F, -metres(z + z0, z + z1)}));
        }
    return positions;
}

std::vector<std::int32_t> counted(std::size_t length) {
    std::vector<std::int32_t> values(length);
    std::int32_t next = 0;
    for (auto& value : values)
        value = next++;
    return values;
}

constexpr std::array one_tile{drawn_tile{0, 0, "013032"}};

/// Region (0, 0) with one drawn tile at its southwest corner.
test::product_input one_tile_world() {
    auto input = test::empty_world();
    input.header.tile_size = metres_per_tile;
    auto& body = input.residents.emplace_back(soil_at({0, 0}, {tile_index(0, 0)}));
    body.planes.front().heights.emplace(tile_count, std::int16_t{25});
    return input;
}

/// The storage of one mesh call, where any two arguments can share bytes.
struct mesh_storage {
    static constexpr std::uint32_t vertices = 6;
    static constexpr std::size_t context = 0, buffers = 128, positions = 256, indices = 384, counts = 512,
                                 outcome = 640, refusal = 768, bytes = 896;
    static constexpr std::size_t positions_end = positions + vertices * sizeof(khaoz_tiles_vec3),
                                 indices_end = indices + vertices * sizeof(std::int32_t);

    std::vector<std::byte> data = std::vector<std::byte>(bytes, std::byte{0xa5});

    template <class T> [[nodiscard]] T* at(std::size_t offset) {
        void* place = &data.at(offset);
        return static_cast<T*>(place);
    }
    template <class T> void put(std::size_t offset, const T& value) {
        REQUIRE(offset + sizeof(T) <= bytes);
        std::memcpy(&data.at(offset), &value, sizeof(T));
    }
};

struct mesh_room {
    std::uint32_t positions, indices;
};

struct mesh_read {
    khaoz_status status;
    std::vector<khaoz_tiles_vec3> positions;
    std::vector<std::int32_t> indices;
    khaoz_tiles_mesh_counts counts;
    khaoz_tiles_product_outcome outcome;
    khaoz_tiles_refusal refusal;

    [[nodiscard]] bool untouched(std::size_t from = 0) const {
        const auto canary = [](std::byte value) { return value == std::byte{0xa5}; };
        return std::ranges::all_of(std::as_bytes(std::span(positions).subspan(from)), canary) &&
               std::ranges::all_of(std::as_bytes(std::span(indices).subspan(from)), canary);
    }
};

mesh_read read_mesh(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context, region_coord region,
                    mesh_room room) {
    mesh_read read;
    const auto dirty = [](void* bytes, std::size_t count) {
        if (count != 0)
            std::memset(bytes, 0xa5, count);
    };
    read.positions.resize(room.positions);
    read.indices.resize(room.indices);
    dirty(read.positions.data(), read.positions.size() * sizeof(khaoz_tiles_vec3));
    dirty(read.indices.data(), read.indices.size() * sizeof(std::int32_t));
    dirty(&read.counts, sizeof(read.counts));
    dirty(&read.outcome, sizeof(read.outcome));
    dirty(&read.refusal, sizeof(read.refusal));
    const khaoz_tiles_mesh_buffers buffers{read.positions.data(), read.indices.data(), room.positions, room.indices};
    read.status = test::with_hostile_fp([&] {
        return khaoz_tiles_read_ground_mesh(lease, &context, {region.rx, region.rz}, 0, &buffers, &read.counts,
                                            &read.outcome, &read.refusal);
    });
    return read;
}

} // namespace

TEST_SUITE("tiles_mesh") {
    TEST_CASE("MeshKeepsOrderedRegionLocalVertices") {
        constexpr region_coord home{0, 0}, east{1, 0};
        constexpr region_coord distant{std::numeric_limits<std::int32_t>::max() / 64,
                                       std::numeric_limits<std::int32_t>::min() / 64};
        constexpr std::array drawn{drawn_tile{0, 0, "013032"}, drawn_tile{9, 0, "047413432427"},
                                   drawn_tile{3, 2, "013032"}, drawn_tile{63, 63, "013032"}};
        const auto ground = [](region_coord coord) {
            auto body = soil_at(
                coord, {tile_index(0, 0), tile_index(5, 0), tile_index(9, 0), tile_index(3, 2), tile_index(63, 63)});
            auto& plane = body.planes.front();
            plane.heights.emplace(tile_count, std::int16_t{25});
            plane.settings.emplace(tile_count, std::uint8_t{0})[tile_index(5, 0)] = tile_setting::NoDraw;
            plane.overlay.emplace(tile_count, std::uint16_t{0})[tile_index(9, 0)] = 6;
            plane.overlay_shape.emplace(tile_count, tile_cut::CornerQuarter);
            return body;
        };
        auto input = test::empty_world();
        input.header.tile_size = metres_per_tile;
        input.residents = {ground(home), ground(east), ground(distant)};
        test::product_document document;
        const auto world = document.publish(input);

        const khaoz::fp::FpScope scope;
        const auto expected = flat_positions(drawn);
        for (const auto region : {home, distant}) {
            CAPTURE(region.rx);
            product_outcome outcome;
            const auto mesh = build_ground_mesh(scope, *world.snapshot, region, 0, outcome);
            CHECK_FALSE(outcome.failed());
            CHECK((raw_positions(mesh.positions) == expected));
            CHECK((mesh.indices == counted(expected.size())));
        }
    }

    TEST_CASE("MeshExportLeavesSharedStorageAloneAndClearsTheRest") {
        using storage = mesh_storage;
        test::product_document document;
        const auto world = document.publish(one_tile_world());
        const std::array<std::size_t, 3> sizes{sizeof(khaoz_tiles_mesh_counts), sizeof(khaoz_tiles_product_outcome),
                                               sizeof(khaoz_tiles_refusal)};
        struct attempt {
            std::size_t positions = storage::positions, indices = storage::indices;
            std::array<std::size_t, 3> records{storage::counts, storage::outcome, storage::refusal};
            std::array<bool, 3> clears{true, true, true};
        };
        const auto check = [&](const attempt& tried, khaoz_status expected) {
            CAPTURE(tried.positions);
            CAPTURE(tried.indices);
            CAPTURE(tried.records[0]);
            CAPTURE(tried.records[1]);
            CAPTURE(tried.records[2]);
            storage call;
            call.put(storage::context, world.context);
            call.put(storage::buffers, khaoz_tiles_mesh_buffers{call.at<khaoz_tiles_vec3>(tried.positions),
                                                                call.at<std::int32_t>(tried.indices), storage::vertices,
                                                                storage::vertices});
            auto wanted = call.data;
            for (std::size_t i = 0; i < sizes.size(); ++i)
                if (tried.clears.at(i))
                    std::memset(&wanted.at(tried.records.at(i)), 0, sizes.at(i));
            if (expected == KHAOZ_OK) {
                const auto positions = flat_positions(one_tile);
                const auto indices = counted(positions.size());
                const khaoz_tiles_mesh_counts counts{storage::vertices, storage::vertices, storage::vertices,
                                                     storage::vertices};
                std::memcpy(&wanted.at(storage::positions), positions.data(), std::span(positions).size_bytes());
                std::memcpy(&wanted.at(storage::indices), indices.data(), std::span(indices).size_bytes());
                std::memcpy(&wanted.at(storage::counts), &counts, sizeof(counts));
            }
            CHECK(khaoz_tiles_read_ground_mesh(world.lease.token, call.at<khaoz_tiles_read_context>(storage::context),
                                               {0, 0}, 0, call.at<khaoz_tiles_mesh_buffers>(storage::buffers),
                                               call.at<khaoz_tiles_mesh_counts>(tried.records[0]),
                                               call.at<khaoz_tiles_product_outcome>(tried.records[1]),
                                               call.at<khaoz_tiles_refusal>(tried.records[2])) == expected);
            CHECK((call.data == wanted));
        };
        check({}, KHAOZ_OK);

        for (std::size_t i = 0; i < sizes.size(); ++i) {
            attempt shared;
            shared.clears.at(i) = false;
            for (const auto offset : {storage::context + 8, storage::buffers + 8, storage::positions_end - 8,
                                      storage::indices_end - 8, attempt{}.records.at(i) + 1}) {
                shared.records.at(i) = offset;
                check(shared, KHAOZ_ERROR_INVALID_ARGUMENT);
            }
            attempt mutual;
            const auto next = (i + 1) % sizes.size();
            mutual.records.at(i) = mutual.records.at(next);
            mutual.clears.at(i) = mutual.clears.at(next) = false;
            check(mutual, KHAOZ_ERROR_INVALID_ARGUMENT);
        }
        for (const auto offset : {storage::context, storage::buffers, storage::positions + 1}) {
            attempt moved;
            moved.positions = offset;
            check(moved, KHAOZ_ERROR_INVALID_ARGUMENT);
        }
        for (const auto offset :
             {storage::context, storage::buffers, storage::indices + 1, storage::positions_end - 4}) {
            attempt moved;
            moved.indices = offset;
            check(moved, KHAOZ_ERROR_INVALID_ARGUMENT);
        }

        std::array<khaoz_tiles_vec3, storage::vertices> positions{};
        std::array<std::int32_t, storage::vertices> indices{};
        const khaoz_tiles_mesh_buffers no_positions{nullptr, indices.data(), storage::vertices, storage::vertices};
        const khaoz_tiles_mesh_buffers no_indices{positions.data(), nullptr, storage::vertices, storage::vertices};
        const khaoz_tiles_mesh_buffers* const no_buffers = nullptr;
        for (const auto* buffers : {no_buffers, &no_positions, &no_indices}) {
            khaoz_tiles_mesh_counts counts;
            khaoz_tiles_product_outcome outcome;
            khaoz_tiles_refusal refusal;
            std::memset(&counts, 0xa5, sizeof(counts));
            std::memset(&outcome, 0xa5, sizeof(outcome));
            std::memset(&refusal, 0xa5, sizeof(refusal));
            CHECK(khaoz_tiles_read_ground_mesh(world.lease.token, &world.context, {0, 0}, 0, buffers, &counts, &outcome,
                                               &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK((all_zero(counts) && all_zero(outcome) && all_zero(refusal)));
        }
        CHECK((all_zero(positions) && all_zero(indices)));
    }

    TEST_CASE("MeshExportFillsBothArraysOrNeither") {
        constexpr region_coord home{0, 0}, broken{4, 0}, nothing{9, 9};
        auto input = one_tile_world();
        auto& body =
            input.residents.emplace_back(soil_at(broken, {tile_index(1, 0), tile_index(3, 0), tile_index(0, 1)}));
        auto& plane = body.planes.front();
        // Tile (3, 0) comes first and misses its shape. Tile (0, 1) misses its northern heights.
        plane.heights.emplace(tile_index(10, 1), std::int16_t{25});
        plane.overlay_shape.emplace(3, tile_cut::Full);
        test::product_document document;
        auto world = document.publish(input);
        auto context = world.context;
        const auto lease = world.lease.token;
        constexpr mesh_room whole{6, 6};

        for (const auto room : {mesh_room{0, 0}, mesh_room{5, 6}, mesh_room{6, 5}}) {
            CAPTURE(room.positions);
            CAPTURE(room.indices);
            const auto read = read_mesh(lease, context, home, room);
            CHECK(read.status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK(read.counts.positions_required == 6);
            CHECK(read.counts.indices_required == 6);
            CHECK(read.counts.positions_written == 0);
            CHECK(read.counts.indices_written == 0);
            CHECK((read.untouched() && all_zero(read.outcome) && all_zero(read.refusal)));
        }
        const auto wide = read_mesh(lease, context, home, {7, 8});
        CHECK(wide.status == KHAOZ_OK);
        CHECK((wide.counts.positions_written == 6 && wide.counts.indices_written == 6));
        CHECK((all_zero(wide.outcome) && all_zero(wide.refusal)));
        const std::vector<khaoz_tiles_vec3> positions(wide.positions.begin(), wide.positions.begin() + 6);
        CHECK((raw_positions(positions) == flat_positions(one_tile)));
        CHECK((std::vector(wide.indices.begin(), wide.indices.begin() + 6) == counted(6)));
        CHECK(wide.untouched(6));

        const auto empty = read_mesh(lease, context, nothing, {0, 0});
        CHECK(empty.status == KHAOZ_OK);
        CHECK((all_zero(empty.counts) && all_zero(empty.outcome) && all_zero(empty.refusal)));

        const auto failed = read_mesh(lease, context, broken, whole);
        CHECK(failed.status == KHAOZ_OK);
        CHECK(failed.outcome.kind == KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE);
        CHECK(failed.outcome.field == KHAOZ_TILES_OUTCOME_FIELD_OVERLAY_SHAPE);
        CHECK((failed.outcome.rx == broken.rx && failed.outcome.index == 3));
        CHECK((failed.untouched() && all_zero(failed.counts) && all_zero(failed.refusal)));
        product_outcome outcome;
        const auto partial = build_ground_mesh(khaoz::fp::FpScope{}, *world.snapshot, broken, 0, outcome);
        CHECK((outcome.failed() && partial.positions.empty() && partial.indices.empty()));

        const auto clear = [&](khaoz_status status) {
            const auto read = read_mesh(lease, context, home, whole);
            CHECK(read.status == status);
            CHECK((read.untouched() && all_zero(read.counts) && all_zero(read.outcome)));
            return read.refusal;
        };
        ++context.expected_lineage;
        CHECK(clear(KHAOZ_OK).reason == KHAOZ_TILES_WRONG_LINEAGE);
        --context.expected_lineage;
        --context.byte_size;
        CHECK(all_zero(clear(KHAOZ_ERROR_INVALID_ARGUMENT)));
        ++context.byte_size;
        REQUIRE(world.lease.release() == KHAOZ_OK);
        CHECK(all_zero(clear(KHAOZ_ERROR_STALE_HANDLE)));
    }
}
