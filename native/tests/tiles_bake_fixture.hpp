#pragma once

#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_manifest_frame.hpp"
#include "tiles_map_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_trace_rows.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/tiles/collision_bake.hpp"
#include "worldstore_checks.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <iterator>
#include <optional>
#include <span>
#include <string>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {

/// A ground world, its counted archetypes, then the counted object slots of each region.
inline test::product_input read_bake_world(row_reader& input) {
    auto world = read_ground_world(input);
    auto& archetypes = world.catalog.emplace().archetypes;
    for (auto left = input.count(16); left > 0; --left) {
        auto& row = archetypes.emplace_back();
        row.id = read_key(input);
        row.key = required_row(row.id);
        row.source_name = std::string("bake");
        row.collision = static_cast<collision_kind>(integer(input));
        row.size_x = integer(input);
        row.size_z = integer(input);
    }
    for (auto& body : world.residents)
        for (auto left = input.count(4); left > 0; --left) {
            auto& slot = body.objects.emplace_back();
            if (input.word() == 0)
                continue;
            auto& object = slot.emplace();
            object.archetype_id = read_key(input);
            object.x = integer(input);
            object.z = integer(input);
            object.plane = integer(input);
            object.rotation = integer(input);
        }
    return world;
}

inline std::optional<std::uint32_t> length(std::size_t count) { return static_cast<std::uint32_t>(count); }

/// Adds a whole result: the regions in map order with runs of equal flags, then the operations in order.
inline void add_result(manifest_frame& rows, const collision_result& baked) {
    rows.signed_word(1, baked.plane_count);
    rows.number(2, field_type::u32, length(baked.regions.size()));
    for (const auto& [region, flag_offset, flag_count] : baked.regions) {
        rows.signed_word(3, region.rx);
        rows.signed_word(4, region.rz);
        for (auto left = std::span(baked.flags).subspan(flag_offset, flag_count); !left.empty();) {
            const auto bits = left.front();
            const auto end = std::ranges::find_if(left, [bits](std::uint16_t next) { return next != bits; });
            const auto run = static_cast<std::size_t>(std::distance(left.begin(), end));
            rows.number(5, field_type::u32, length(run));
            rows.number(6, field_type::u16, std::optional(bits));
            left = left.subspan(run);
        }
    }
    rows.number(7, field_type::u32, length(baked.operations.size()));
    for (const auto& [region, action] : baked.operations) {
        rows.number(8, field_type::u8, std::optional(static_cast<std::uint8_t>(action)));
        rows.signed_word(9, region.rx);
        rows.signed_word(10, region.rz);
    }
}

} // namespace khaoz::worlddata::tiles::trace

namespace khaoz::test {

/// Soil at 25 cm on every tile of every plane, with settings that allow walking.
inline tiles::region_block soil(tiles::region_coord coord, std::size_t planes = 1) {
    auto body = empty_region(coord, planes);
    for (auto& ground : body.planes) {
        ground.heights.emplace(tiles::plane_tiles, std::int16_t{25});
        ground.underlay.emplace(tiles::plane_tiles, std::uint16_t{9});
        ground.settings.emplace(tiles::plane_tiles, std::uint8_t{0});
    }
    return body;
}

/// A two by one solid of the fixture catalog.
inline tiles::region_object oak(tiles::tile_coord anchor, std::int32_t rotation = 0) {
    tiles::region_object object;
    object.archetype_id = std::string("oak");
    object.x = anchor.x;
    object.z = anchor.z;
    object.plane = anchor.plane;
    object.rotation = rotation;
    return object;
}

inline tiles::region_block with_objects(tiles::region_block body,
                                        std::vector<std::optional<tiles::region_object>> objects) {
    body.objects = std::move(objects);
    return body;
}

inline product_input world_of(std::vector<tiles::region_block> residents, std::int32_t plane_count = 1) {
    auto input = empty_world(plane_count);
    input.residents = std::move(residents);
    input.catalog = world_catalog();
    return input;
}

/// The fixture catalog with another size for its only archetype.
inline tiles::catalog_data oak_catalog(tiles::tile_dimensions size) {
    auto catalog = world_catalog();
    catalog.archetypes.front().size_x = size.x;
    catalog.archetypes.front().size_z = size.z;
    return catalog;
}

inline khaoz_tiles_collision_request full_request() {
    khaoz_tiles_collision_request request{};
    request.byte_size = static_cast<std::uint32_t>(sizeof(request));
    request.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    return request;
}

struct bake_answer {
    khaoz_status status;
    khaoz_worldstore_token result;
    khaoz_tiles_product_outcome outcome;
    khaoz_tiles_refusal refusal;
};

inline bake_answer bake(khaoz_worldstore_token lease, const khaoz_tiles_read_context& context,
                        const khaoz_tiles_collision_request& request = full_request()) {
    bake_answer answer;
    dirty(answer);
    answer.status = with_hostile_fp([&] {
        return khaoz_tiles_bake_collision(lease, &context, &request, &answer.result, &answer.outcome, &answer.refusal);
    });
    return answer;
}

inline khaoz_status release_result(khaoz_worldstore_token token) {
    return with_hostile_fp([&] { return khaoz_tiles_release_collision(token); });
}

/// Releases a baked result on scope exit unless the test released it.
class owned_result {
  public:
    explicit owned_result(const product_publication& world,
                          const khaoz_tiles_collision_request& request = full_request()) {
        const auto answer = bake(world.lease.token, world.context, request);
        REQUIRE(answer.status == KHAOZ_OK);
        REQUIRE(answer.result != 0);
        CHECK((all_zero(answer.outcome) && all_zero(answer.refusal)));
        token = answer.result;
    }
    ~owned_result() {
        if (token != 0)
            khaoz_tiles_release_collision(token);
    }
    owned_result(const owned_result&) = delete;
    owned_result& operator=(const owned_result&) = delete;

    khaoz_status release() { return release_result(std::exchange(token, 0)); }

    khaoz_worldstore_token token{};
};

struct result_room {
    std::uint32_t regions, flags, operations;
};

struct result_copy {
    khaoz_status status;
    std::vector<khaoz_tiles_collision_region> regions;
    std::vector<std::uint16_t> flags;
    std::vector<khaoz_tiles_collision_operation> operations;
    khaoz_tiles_collision_counts counts;
    khaoz_tiles_refusal refusal;

    [[nodiscard]] bool untouched() const {
        const auto kept = [](const auto& rows) {
            return std::ranges::all_of(std::as_bytes(std::span(rows)),
                                       [](std::byte value) { return value == std::byte{canary}; });
        };
        return kept(regions) && kept(flags) && kept(operations);
    }
};

inline result_copy empty_copy(result_room room) {
    result_copy copy;
    const auto allocate = [](auto& rows, std::uint32_t count) {
        rows.resize(count);
        for (auto& row : rows)
            dirty(row);
    };
    allocate(copy.regions, room.regions);
    allocate(copy.flags, room.flags);
    allocate(copy.operations, room.operations);
    dirty(copy.counts, copy.refusal);
    return copy;
}

inline khaoz_status fill(khaoz_worldstore_token token, result_copy& copy) {
    khaoz_tiles_collision_buffers buffers{};
    buffers.regions = copy.regions.data();
    buffers.flags = copy.flags.data();
    buffers.operations = copy.operations.data();
    buffers.region_capacity = static_cast<std::uint32_t>(copy.regions.size());
    buffers.flag_capacity = static_cast<std::uint32_t>(copy.flags.size());
    buffers.operation_capacity = static_cast<std::uint32_t>(copy.operations.size());
    return khaoz_tiles_read_collision(token, &buffers, &copy.counts, &copy.refusal);
}

inline result_copy read_result(khaoz_worldstore_token token, result_room room) {
    auto copy = empty_copy(room);
    copy.status = with_hostile_fp([&] { return fill(token, copy); });
    return copy;
}

inline tiles::product_outcome outcome_at(khaoz_tiles_outcome_kind kind, khaoz_tiles_outcome_field field,
                                         tiles::region_coord region) {
    tiles::product_outcome outcome;
    outcome.kind = kind;
    outcome.field = field;
    outcome.region = region;
    return outcome;
}

inline void check_outcome(const khaoz_tiles_product_outcome& record, const tiles::product_outcome& expected) {
    CHECK(record.kind == expected.kind);
    CHECK(record.parameter == expected.parameter);
    CHECK(record.field == expected.field);
    CHECK(record.reserved == 0);
    const auto bit = [](bool present, khaoz_tiles_outcome_presence flag) {
        return present ? static_cast<std::uint32_t>(flag) : 0U;
    };
    CHECK(record.presence == (bit(expected.region.has_value(), KHAOZ_TILES_OUTCOME_HAS_KEY) |
                              bit(expected.plane.has_value(), KHAOZ_TILES_OUTCOME_HAS_PLANE) |
                              bit(expected.index.has_value(), KHAOZ_TILES_OUTCOME_HAS_INDEX)));
    const auto region = expected.region.value_or(tiles::region_coord{});
    CHECK((record.rx == region.rx && record.rz == region.rz));
    CHECK((record.plane == expected.plane.value_or(0) && record.index == expected.index.value_or(0)));
}

} // namespace khaoz::test
