#include "common/fp_scope.hpp"
#include "tiles_bake_fixture.hpp"
#include "tiles_channel_rows.hpp"
#include "tiles_cover_fixture.hpp"
#include "tiles_handover_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_world_replay.hpp"
#include "worlddata/tiles/catalog_copy.hpp"
#include "worlddata/tiles/clearance_plan.hpp"
#include "worlddata/tiles/clearance_query.hpp"
#include "worlddata/tiles/clearance_result.hpp"
#include "worlddata/tiles/collision_rebake.hpp"
#include "worlddata/tiles/format_copy.hpp"
#include "worlddata/tiles/manifest_write.hpp"
#include "worlddata/tiles/marker_index.hpp"
#include "worlddata/tiles/physics_rows.hpp"
#include "worlddata/tiles/region_write.hpp"
#include "worlddata/tiles/row_codec.hpp"
#include "worlddata/tiles/tile_identity.hpp"
#include "worlddata/tiles/walk_queries.hpp"
#include "worldstore_test_document.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
#include <map>
#include <ostream>
#include <span>
#include <stdexcept>
#include <string>
#include <tuple>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
namespace channels = test::channels;
using khaoz::fp::FpScope;

constexpr region_coord origin{0, 0}, known{0, 1};

struct paired_versions {
    const FpScope& scope;
    const test::product_publication& single;
    const test::product_publication& twin;
    const test::product_input& authored;
    region_coord region;

    template <class Reader> void compare(const Reader& read) const {
        const auto before = read(single), after = read(twin);
        CHECK((before == after));
    }
};

auto point(vec3 value) { return std::array{value.x, value.y, value.z}; }
auto turn(quat value) { return std::array{value.x, value.y, value.z, value.w}; }

auto refusal_fields(const khaoz_tiles_refusal& refusal) {
    std::vector<std::uint8_t> detail;
    if (refusal.detail) {
        std::uint32_t required = 0;
        REQUIRE(khaoz_tiles_read_refusal(refusal.detail, nullptr, 0, &required) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        detail.resize(required);
        REQUIRE(khaoz_tiles_read_refusal(refusal.detail, detail.data(), required, &required) == KHAOZ_OK);
        REQUIRE(khaoz_tiles_release_refusal(refusal.detail) == KHAOZ_OK);
    }
    return std::tuple(refusal.present, refusal.family, refusal.has_reason, refusal.reason, refusal.scalar_presence,
                      refusal.rx, refusal.rz, refusal.plane, refusal.object_id, refusal.reserved, refusal.reserved2,
                      std::move(detail));
}

auto box_fields(const sourced_box& row) {
    const auto& box = row.placed;
    return std::tuple(row.source, point(box.centre), point(box.half_extents), box.bottom, box.top, box.yaw_degrees,
                      turn(box.orientation));
}

auto deck_fields(const sourced_deck& row) {
    return std::tuple(row.source, row.object_id, point(row.centre), point(row.half_extents), turn(row.orientation));
}

template <class Rows, class Fields> auto fields_of(const Rows& rows, const Fields& fields) {
    std::vector<decltype(fields(rows.front()))> values;
    values.reserve(rows.size());
    for (const auto& row : rows)
        values.push_back(fields(row));
    return values;
}

void compare_channels(const paired_versions& worlds) {
    worlds.compare([&](const auto& world) {
        tile_product_cache cache;
        const version_lease held(world.snapshot);
        const auto products = channels::admitted_products(
            cache, held, channels::request_of(world.context, worlds.region, 0, channels::every_channel));
        return channels::digests_of(products);
    });
}

void compare_description(const paired_versions& worlds) {
    worlds.compare([](const auto& world) {
        tile_product_cache cache;
        const version_lease held(world.snapshot);
        return channels::digest_of(*channels::admitted_description(cache, held, world.context.expected_lineage));
    });
}

void compare_interiors(const paired_versions& worlds) {
    worlds.compare([](const auto& world) {
        tile_product_cache cache;
        const version_lease held(world.snapshot);
        return channels::digest_of(*channels::admitted_interiors(cache, held, world.context));
    });
}

void compare_facts(const paired_versions& worlds) {
    worlds.compare([&](const auto& world) {
        const auto& snapshot = *world.snapshot;
        CHECK_FALSE(check_complete(snapshot).reason);
        CHECK_FALSE(first_mismatch(snapshot));
        return std::tuple(is_readable(snapshot), is_compact(worlds.scope, snapshot),
                          is_cover_compact(worlds.scope, snapshot));
    });
}

void compare_admission(const paired_versions& worlds) {
    for (const auto need : {product_need::world, product_need::catalog, product_need::clearance})
        for (const auto choice : {0, 1, 2}) {
            CAPTURE(need);
            CAPTURE(choice);
            worlds.compare([&](const auto& world) {
                auto context = world.context;
                if (choice == 1)
                    ++context.expected_binding;
                if (choice == 2)
                    context.expected_binding = 0;
                const auto result = admit_product(*world.snapshot, context, need);
                if (!result.reason)
                    CHECK(result.value.generation == world.snapshot->generation());
                return std::tuple(result.value.admitted, result.value.membership, result.value.canonical_valid,
                                  result.reason, result.region, result.plane, result.field);
            });
        }
}

void compare_public_admission(const paired_versions& worlds) {
    for (const auto coord : {worlds.region, known, region_coord{3, 7}})
        for (const auto operation : {KHAOZ_TILES_MEMBERSHIP, KHAOZ_TILES_FIELDS})
            for (const std::int32_t plane : {0, 2}) {
                if (operation == KHAOZ_TILES_MEMBERSHIP && plane != 0)
                    continue;
                CAPTURE(coord.rx);
                CAPTURE(coord.rz);
                CAPTURE(operation);
                CAPTURE(plane);
                worlds.compare([&](const test::product_publication& world) {
                    requirement request{};
                    request.byte_size = sizeof(request);
                    request.abi_version = khaoz_native_abi_version();
                    request.context = world.context;
                    request.operation = static_cast<std::uint8_t>(operation);
                    request.rx = coord.rx;
                    request.rz = coord.rz;
                    if (operation == KHAOZ_TILES_FIELDS) {
                        request.plane = plane;
                        request.layers = region_plane::full;
                        request.objects = request.markers = 1;
                    }
                    khaoz_tiles_admission_result result{};
                    khaoz_tiles_refusal refusal{};
                    const auto status = khaoz_tiles_check_admission(world.lease.token, &request, &result, &refusal);
                    CHECK(status == KHAOZ_OK);
                    const bool resident = std::ranges::any_of(worlds.authored.residents,
                                                              [&](const auto& row) { return row.coord == coord; });
                    const bool listed =
                        std::ranges::any_of(required_row(worlds.authored.header.regions), [&](const auto& item) {
                            const auto& row = required_row(item);
                            return coord == region_coord{row.rx, row.rz};
                        });
                    const auto membership = resident ? KHAOZ_TILES_RESIDENT
                                            : listed ? KHAOZ_TILES_UNLOADED
                                                     : KHAOZ_TILES_ABSENT;
                    const bool fields = operation == KHAOZ_TILES_FIELDS;
                    const bool admitted = !fields || (resident && plane < worlds.authored.header.plane_count);
                    CHECK(result.admitted == static_cast<std::uint8_t>(admitted));
                    CHECK(result.membership == (admitted ? static_cast<std::uint32_t>(membership) : 0U));
                    CHECK(result.generation == (admitted ? world.snapshot->generation() : 0));
                    CHECK(result.canonical_valid == static_cast<std::uint8_t>(admitted && fields));
                    const auto details = refusal_fields(refusal);
                    if (admitted) {
                        CHECK(refusal.present == 0);
                    } else if (resident) {
                        CHECK(refusal.present == 1);
                        CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
                        CHECK(refusal.has_reason == 1);
                        CHECK(refusal.reason == KHAOZ_TILES_UNCOVERED_FIELD);
                        CHECK(refusal.scalar_presence == (KHAOZ_TILES_HAS_REGION | KHAOZ_TILES_HAS_PLANE));
                        CHECK(refusal.rx == coord.rx);
                        CHECK(refusal.rz == coord.rz);
                        CHECK(refusal.plane == plane);
                        CHECK(refusal.detail != 0);
                        const std::vector<std::uint8_t> plane_detail{1, 0, 0, 0,   2,   0,   11,  1,  5,
                                                                     0, 0, 0, 'p', 'l', 'a', 'n', 'e'};
                        CHECK(std::get<11>(details) == plane_detail);
                    } else {
                        test::check_reason(refusal, KHAOZ_TILES_INCOMPLETE_SCOPE);
                    }
                    return std::tuple(status, result.membership, result.admitted, result.reserved, details);
                });
            }
}

std::string baked_rows(const collision_result& result) {
    trace::manifest_frame frame;
    trace::add_result(frame, result);
    return frame.encode(1);
}

void compare_bakes(const paired_versions& worlds) {
    test::exported_map prior;
    prior.publish(test::two_plane_map());
    const auto held = prior.current();
    const auto flags = map_view(*held.snapshot);
    worlds.compare([&](const auto& world) {
        product_outcome baked, rebaked;
        const auto result = bake_collision(worlds.scope, *world.snapshot, baked);
        const auto edited = rebake_collision(worlds.scope, *world.snapshot, flags, {0, 0, 8, 8}, 0, rebaked);
        return std::tuple(baked, baked_rows(result), rebaked, baked_rows(edited));
    });
}

void compare_boxes(const paired_versions& worlds) {
    worlds.compare([&](const auto& world) {
        product_outcome outcome;
        const auto found = read_placed_boxes(worlds.scope, *world.snapshot, worlds.region, 0, outcome);
        return std::tuple(outcome, fields_of(found, box_fields));
    });
}

void compare_physics(const paired_versions& worlds) {
    worlds.compare([&](const auto& world) {
        product_outcome outcome;
        const auto found = physics_rows(worlds.scope, *world.snapshot, worlds.region, 0, 0.25F, outcome);
        return std::tuple(outcome, fields_of(found.boxes, box_fields), fields_of(found.decks, deck_fields));
    });
}

void compare_placement(const paired_versions& worlds) {
    worlds.compare([&](const auto& world) {
        khaoz_tiles_placement_desc request{};
        request.byte_size = sizeof(request);
        request.abi_version = khaoz_native_abi_version();
        request.region = {worlds.region.rx, worlds.region.rz};
        request.mode = KHAOZ_TILES_PLACEMENT_ATTACHED;
        request.origin_x = worlds.region.rx * region_edge + 7;
        request.origin_z = worlds.region.rz * region_edge - 5;
        khaoz_tiles_placement_row placed{};
        khaoz_tiles_product_outcome outcome{};
        khaoz_tiles_refusal refusal{};
        const auto status =
            khaoz_tiles_place_object(world.lease.token, &world.context, &request, &placed, &outcome, &refusal);
        CHECK(status == KHAOZ_OK);
        CHECK(placed.has_object == 1);
        const auto fault = std::tuple(outcome.kind, outcome.parameter, outcome.field, outcome.presence, outcome.rx,
                                      outcome.rz, outcome.plane, outcome.index, outcome.reserved);
        return std::tuple(status, fault, refusal_fields(refusal), placed.object_id, placed.region.rx, placed.region.rz,
                          placed.object_slot, placed.anchor_tile.x, placed.anchor_tile.z, placed.anchor_tile.plane,
                          placed.rotation, placed.rotated_size_x, placed.rotated_size_z, placed.yaw_radians,
                          placed.cos_yaw, placed.sin_yaw, placed.anchor.x, placed.anchor.y, placed.anchor.z,
                          placed.anchor_local_x, placed.anchor_local_z, std::to_array(placed.local_to_world),
                          std::to_array(placed.orientation), placed.has_object, placed.resolved, placed.roof,
                          placed.reserved);
    });
}

void compare_walk_queries(const paired_versions& worlds) {
    worlds.compare([&](const auto& world) {
        product_outcome sampled, traced;
        const auto height = sample_walk_surface(worlds.scope, *world.snapshot, {3.5F, -4.5F, 0}, sampled);
        const auto hit = raycast_walk_surface(worlds.scope, *world.snapshot,
                                              {0, {3.5F, 10.0F, -4.5F}, {0.0F, -1.0F, 0.0F}, 20.0F}, traced);
        return std::tuple(sampled, height.found, height.metres, traced, hit.found, hit.tile, point(hit.point),
                          hit.distance_metres);
    });
}

void compare_clearance(const paired_versions& worlds) {
    worlds.compare([&](const auto& world) {
        product_outcome outcome;
        const auto plan = plan_clearance(worlds.scope, world.snapshot, outcome);
        REQUIRE(plan);
        std::vector<clearance_mesh_input> meshes(plan->resources.size());
        const auto checked = check_clearance(worlds.scope, *plan, meshes, {});
        const auto result = materialize_clearance_result(*plan, checked);
        const auto place = [](const khaoz_tiles_text_range& text) {
            return std::tuple(text.offset_bytes, text.length_bytes, text.present);
        };
        const auto object = [&](const khaoz_tiles_clearance_object& row) {
            return std::tuple(row.id, row.tile.x, row.tile.z, row.tile.plane, place(row.archetype));
        };
        const auto issues = fields_of(result.issues, [&](const khaoz_tiles_clearance_issue& row) {
            return std::tuple(row.code, row.side, row.mesh_failure, row.presence, row.tag_offset, row.tag_count,
                              row.resource, row.element, row.depth, row.requested_cells, place(row.rule),
                              place(row.piece), place(row.mesh_ref), row.region.rx, row.region.rz, object(row.subject),
                              object(row.obstacle));
        });
        const auto& failure = result.failure;
        const auto& fault = failure.outcome;
        return std::tuple(outcome, plan->rules.size(), plan->objects.size(), plan->resources.size(), issues,
                          fields_of(result.tags, place), result.text_utf16le, failure.kind, failure.object_id,
                          failure.region.rx, failure.region.rz, failure.slot, failure.plane, failure.resource,
                          fault.kind, fault.parameter, fault.field, fault.presence, fault.rx, fault.rz, fault.plane,
                          fault.index);
    });
}

using file_bytes = std::pair<std::vector<std::uint8_t>, std::vector<std::uint8_t>>;

file_bytes manifest_rows_of(const version& snapshot) {
    khaoz_tiles_manifest_counts counts{};
    refusal_detail error;
    REQUIRE(copy_manifest(snapshot, {}, counts, error) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    file_bytes rows;
    rows.first.resize(counts.rows_required);
    rows.second.resize(counts.loaded_required);
    REQUIRE(copy_manifest(snapshot,
                          {rows.first.data(), rows.second.data(), counts.rows_required, counts.loaded_required}, counts,
                          error) == KHAOZ_OK);
    return rows;
}

void compare_manifest_rows(const paired_versions& worlds) {
    worlds.compare([&](const auto& world) {
        const auto [bytes, flags] = manifest_rows_of(*world.snapshot);
        const void* data = bytes.data();
        manifest header;
        REQUIRE(decode_manifest_rows({static_cast<const char*>(data), bytes.size()}, header));
        auto& entries = required_row(header.regions);
        REQUIRE(entries.size() == flags.size());
        std::vector<region_coord> loaded;
        std::vector<region_coord> known_order;
        std::map<std::pair<std::int32_t, std::int32_t>, nullable_manifest_text> known_rows;
        for (std::size_t i = 0; i < entries.size(); ++i) {
            const auto& row = required_row(entries.at(i));
            if (flags.at(i)) {
                CHECK_FALSE(row.hash);
                loaded.push_back({row.rx, row.rz});
            } else {
                known_order.push_back({row.rx, row.rz});
                CHECK(known_rows.emplace(std::pair(row.rx, row.rz), row.hash).second);
            }
        }
        CHECK(std::ranges::equal(loaded, worlds.authored.residents, {}, std::identity{}, &test::region_draft::coord));
        decltype(known_rows) expected;
        for (const auto& item : required_row(worlds.authored.header.regions)) {
            const auto& row = required_row(item);
            expected.emplace(std::pair(row.rx, row.rz), row.hash);
        }
        CHECK(known_rows == expected);
        std::vector<region_coord> sorted;
        sorted.reserve(expected.size());
        for (const auto& [key, hash] : expected)
            sorted.push_back({key.first, key.second});
        CHECK(known_order == sorted);
        std::vector<std::uint8_t> expected_flags(sorted.size(), 0);
        expected_flags.resize(entries.size(), 1);
        CHECK(flags == expected_flags);
        header.regions.emplace();
        return std::pair(encode_manifest_rows(header), std::move(known_rows));
    });
}

void compare_catalog_rows(const paired_versions& worlds) {
    for (const auto choice : {0, 1, 2}) {
        CAPTURE(choice);
        worlds.compare([&](const auto& world) {
            auto context = world.context;
            if (choice == 1)
                ++context.expected_binding;
            if (choice == 2)
                context.expected_binding = 0;
            khaoz_tiles_catalog_counts counts{};
            khaoz_tiles_refusal refusal{};
            khaoz_tiles_catalog_buffers buffers{};
            const auto status = khaoz_tiles_copy_catalog(world.lease.token, &context, &buffers, &counts, &refusal);
            file_bytes bytes;
            const bool selected = world.context.expected_binding != 0;
            if (choice == 0 && selected) {
                CHECK(status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            } else {
                CHECK(status == KHAOZ_OK);
                test::check_reason(refusal, selected ? KHAOZ_TILES_WRONG_BINDING : KHAOZ_TILES_CATALOG_UNAVAILABLE);
            }
            if (status == KHAOZ_ERROR_INSUFFICIENT_CAPACITY) {
                bytes.first.resize(counts.materials_required);
                bytes.second.resize(counts.archetypes_required);
                buffers = {bytes.first.data(), bytes.second.data(), counts.materials_required,
                           counts.archetypes_required};
                REQUIRE(khaoz_tiles_copy_catalog(world.lease.token, &context, &buffers, &counts, &refusal) == KHAOZ_OK);
                CHECK(counts.lineage == context.expected_lineage);
                CHECK(counts.binding == context.expected_binding);
            } else {
                CHECK(counts.lineage == 0);
                CHECK(counts.binding == 0);
            }
            return std::tuple(status, counts.materials_required, counts.materials_written, counts.archetypes_required,
                              counts.archetypes_written, refusal_fields(refusal), std::move(bytes));
        });
    }
}

void compare_region_rows(const paired_versions& worlds) {
    worlds.compare([&](const auto& world) {
        khaoz_tiles_region_counts counts{};
        refusal_detail error;
        REQUIRE(copy_region(*world.snapshot, worlds.region, {}, counts, error) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        std::vector<std::uint8_t> rows(counts.rows_required);
        REQUIRE(copy_region(*world.snapshot, worlds.region, {rows.data(), nullptr, counts.rows_required, 0}, counts,
                            error) == KHAOZ_OK);
        CHECK(counts.verified_original == 0);
        CHECK(counts.canonical_valid == 1);
        const auto* body = find_region(*world.snapshot, worlds.region);
        REQUIRE(body);
        CHECK(counts.revision == body->generation());
        const void* data = rows.data();
        const std::string_view encoded(static_cast<const char*>(data), rows.size());
        row_codec::reader reader(encoded);
        CHECK(reader.number<std::int32_t>(1) == worlds.region.rx);
        CHECK(reader.number<std::int32_t>(2) == worlds.region.rz);
        CHECK(reader.number<std::uint64_t>(3) == counts.revision);
        auto fields = test::split_rows(encoded);
        CHECK(std::erase_if(fields, [](const auto& field) { return field.id == 3; }) == 1);
        return test::join_rows(fields);
    });
}

save_rows saved_sources(const version& snapshot) {
    save_rows supplied;
    for (const auto entry : known_regions(snapshot)) {
        const auto& hash = *tile_part<source_hash>(snapshot, source_kind, entry.coord());
        supplied.hashes.push_back({entry.key.x, entry.key.z, hash.text});
    }
    return supplied;
}

void compare_files(const paired_versions& worlds) {
    worlds.compare([&](const auto& world) {
        const auto& snapshot = *world.snapshot;
        refusal_detail error;
        std::string bytes;
        auto supplied = saved_sources(snapshot);
        supplied.markers = required_row(tile_part<manifest>(snapshot, manifest_kind)->markers);
        try {
            bytes = write_manifest_file(snapshot, supplied, error);
            CHECK_FALSE(snapshot.find(tile_key(strays_kind)));
        } catch (const write_refused&) {
            REQUIRE(snapshot.find(tile_key(strays_kind)));
            CHECK(error.reason == KHAOZ_TILES_REASON_REGION_OBJECT_OUTSIDE_BOUNDS);
        }
        return std::tuple(bytes, error.reason, error.write_reason, error.admission_reason, error.rx, error.rz,
                          error.object_id, error.tile_x, error.tile_z, error.tile_plane);
    });
}

void compare_marker_index(const paired_versions& worlds) {
    worlds.compare([](const auto& world) {
        refusal_detail error;
        const auto* header = tile_part<manifest>(*world.snapshot, manifest_kind);
        REQUIRE(header);
        const auto rows = index_markers(*world.snapshot, required_row(header->markers), error);
        if (state_of(*world.snapshot, known) == KHAOZ_TILES_UNLOADED) {
            CHECK(std::ranges::any_of(rows, [](auto row) { return ordinal_key(row.name) == u"carried"; }));
            CHECK_FALSE(std::ranges::any_of(rows, [](auto row) { return ordinal_key(row.name) == u"old"; }));
        }
        return fields_of(rows, [](const marker_ref& row) {
            return std::tuple(ordinal_key(row.name), row.x, row.z, row.plane, test::copy_region_tags(row.tags));
        });
    });
}

constexpr std::array<std::uint16_t, 3> raw_hash{'A', 'b', 'C'}, lower_hash{'a', 'b', 'c'};

/// One case for each source of the header, in the order of the identity, with a hash that has both cases of letters.
template <class Header> std::vector<khaoz_tiles_hash_case> unloaded_cases(const Header& header) {
    std::vector<khaoz_tiles_hash_case> cases;
    for (const auto& item : required_row(header.regions)) {
        const auto& row = required_row(item);
        cases.push_back(
            {{row.rx, row.rz}, raw_hash.data(), lower_hash.data(), static_cast<std::uint32_t>(raw_hash.size()), 1});
    }
    std::ranges::sort(cases, {}, [](const auto& row) { return std::pair(row.key.rz, row.key.rx); });
    return cases;
}

void compare_identities(const paired_versions& worlds) {
    for (const auto& authored : worlds.authored.residents) {
        const auto coord = authored.coord;
        const auto body = test::store_region(authored);
        const auto bytes = write_region_text(body);
        const auto digest = sha256(std::as_bytes(std::span(bytes)));
        worlds.compare([&](const auto& world) {
            const auto& snapshot = *world.snapshot;
            CHECK(region_digest(snapshot, coord) == digest);
            refusal_detail error;
            std::string answer;
            try {
                answer = write_region_file(snapshot, coord, error);
                CHECK(answer == bytes);
            } catch (const write_refused&) {
                REQUIRE((error.reason || error.write_reason || error.admission_reason));
            }
            return std::tuple(answer, error.reason, error.write_reason, error.admission_reason, error.rx, error.rz,
                              error.plane, error.object_id, error.tile_x, error.tile_z, error.tile_plane);
        });
    }
    auto cases = unloaded_cases(worlds.authored.header);
    constexpr std::array<std::uint16_t, 3> wrong{'A', 'x', 'C'};
    const auto answer = [&](const version& snapshot, const khaoz_tiles_read_context& context, std::uint32_t kind,
                            std::span<const khaoz_tiles_hash_case> rows) {
        refusal_detail error;
        hash_cases hashes;
        const auto status = identity_inputs(snapshot, context, kind, rows, hashes, error);
        digest256 digest{};
        if (status == KHAOZ_OK) {
            if (kind == KHAOZ_TILES_IDENTITY_WORLD)
                digest = world_identity(worlds.scope, snapshot, hashes);
            else if (kind == KHAOZ_TILES_IDENTITY_CATALOGS)
                digest = catalog_identity(worlds.scope, snapshot);
            else
                digest = combined_identity(worlds.scope, snapshot, hashes);
        }
        return std::tuple(status, error.admission_reason, error.reason, error.rx, error.rz, hashes, digest);
    };
    const auto compare = [&](std::uint32_t kind, std::span<const khaoz_tiles_hash_case> supplied) {
        const auto before = answer(*worlds.single.snapshot, worlds.single.context, kind, supplied);
        const auto after = answer(*worlds.twin.snapshot, worlds.twin.context, kind, supplied);
        CHECK(before == after);
        return after;
    };
    static_cast<void>(compare(KHAOZ_TILES_IDENTITY_CATALOGS, {}));
    for (const auto kind : {KHAOZ_TILES_IDENTITY_WORLD, KHAOZ_TILES_IDENTITY_COMBINED})
        static_cast<void>(compare(static_cast<std::uint32_t>(kind), cases));
    if (!cases.empty()) {
        const auto key = cases.back().key;
        const auto check_case = [&](auto supplied) {
            const auto answer = compare(KHAOZ_TILES_IDENTITY_WORLD, supplied);
            CHECK(std::get<1>(answer) == KHAOZ_TILES_HASH_CASE_MISMATCH);
            CHECK(std::get<3>(answer) == key.rx);
            CHECK(std::get<4>(answer) == key.rz);
        };
        check_case(std::span(cases).first(cases.size() - 1));
        cases.back().raw = wrong.data();
        check_case(std::span(cases));
    }
}

test::product_input sample_world() {
    auto input = test::complete_world();
    auto& authored_sources = input.header.regions.emplace();
    authored_sources.emplace_back(manifest_region{known.rx, known.rz, std::string("AbC")});
    authored_sources.emplace_back(manifest_region{-3, 2, std::string("AbC")});
    if (!input.catalog)
        throw std::logic_error("The fixture requires a catalog");
    auto& archetype = input.catalog->archetypes.front();
    archetype.collision_boxes = {catalog_box{-0.5F, 0.5F, 0.25F, 1.0F, -0.5F, 0.5F, 0.0F}};
    archetype.tags = manifest_text_rows{std::string("tree")};
    input.header.foliage_action = block_action::replace;
    input.header.foliage_layers = {test::cover::grass_on()};
    auto& resident = input.residents.back();
    resident.markers.push_back({std::string("gate"), 5, 6, 0, std::nullopt});
    input.header.markers = {
        manifest_marker{std::string("old"), 1, 1, 0, std::nullopt},
        manifest_marker{std::string("carried"), 1, 65, 0, {manifest_text_rows{std::string("tag")}}}};
    return input;
}

const std::uint8_t* bytes_of(std::string_view text) {
    const void* data = text.data();
    return static_cast<const std::uint8_t*>(data);
}

/// The sample world as a reader of its files builds it, so that an answer about it owes nothing to a hand-over.
struct file_world {
    test::OwnedWorldDocument document;
    test::RetainedLease lease;
    khaoz_tiles_read_context context{static_cast<std::uint32_t>(sizeof(context)), khaoz_native_abi_version(), 0, 0};

    explicit file_world(const test::product_input& authored) {
        std::vector<std::string> bodies;
        std::string listed;
        const auto list = [&](region_coord coord, std::string_view hash) {
            listed += (listed.empty() ? "" : ",") + std::string(R"({"rx":)") + std::to_string(coord.rx) + R"(,"rz":)" +
                      std::to_string(coord.rz) + R"(,"hash":")" + std::string(hash) + R"("})";
        };
        for (const auto& item : required_row(authored.header.regions))
            list({required_row(item).rx, required_row(item).rz}, "AbC");
        for (const auto& region : authored.residents) {
            bodies.push_back(write_region_text(test::store_region(region)));
            list(region.coord, digest_hex(sha256(std::as_bytes(std::span(bodies.back())))));
        }
        const auto world = R"({"formatVersion":1,"id":"w","planeCount":2,"foliageLayers":[{"id":"grass","plane":0,)"
                           R"("originX":-2147483648,"originZ":-2147483648,"cellSize":2147483648,"width":3,"height":3,)"
                           R"("density":"////////////","seed":7,"spacing":2,"scaleMin":1,"scaleMax":1,)"
                           R"("archetypes":[{"id":"grass","weight":1}]}],"regions":[)" +
                           listed + "]}";
        constexpr std::string_view catalog =
            R"({"materials":[{"id":9,"name":"soil","color":"#ffffff"},)"
            R"({"id":4,"name":"water","color":"#ffffff","kind":"Water"}],)"
            R"("archetypes":[{"id":"oak","name":"tree","meshRef":"tree.glb","sizeX":2,"collisionKind":"Solid",)"
            R"("tags":["tree"],"walkSurfaces":[{"height":2}],)"
            R"("collisionBoxes":[{"minX":-0.5,"maxX":0.5,"minY":0.25,"maxY":1,"minZ":-0.5,"maxZ":0.5}]}]})";

        khaoz_tiles_publication_info info{};
        khaoz_tiles_refusal refusal{};
        const auto accepted = [&](khaoz_status status) {
            REQUIRE(status == KHAOZ_OK);
            REQUIRE_FALSE(refusal.present);
        };
        const khaoz_tiles_manifest_desc manifest{static_cast<std::uint32_t>(sizeof(manifest)),
                                                 khaoz_native_abi_version(),
                                                 bytes_of("world"),
                                                 bytes_of(world),
                                                 5,
                                                 static_cast<std::uint32_t>(world.size()),
                                                 KHAOZ_TILES_ORIGINAL,
                                                 0};
        accepted(khaoz_tiles_read_manifest(document.token, &manifest, &info, &refusal));
        context.expected_lineage = info.lineage;
        for (std::size_t i = 0; i < bodies.size(); ++i) {
            const auto coord = authored.residents[i].coord;
            const khaoz_tiles_region_input body{static_cast<std::uint32_t>(sizeof(body)),
                                                khaoz_native_abi_version(),
                                                bytes_of("body"),
                                                bytes_of(bodies[i]),
                                                4,
                                                static_cast<std::uint32_t>(bodies[i].size()),
                                                {coord.rx, coord.rz}};
            accepted(khaoz_tiles_read_original_region(document.token, &body, &info, &refusal));
        }
        const khaoz_tiles_catalog_source source{static_cast<std::uint32_t>(sizeof(source)),
                                                khaoz_native_abi_version(),
                                                bytes_of("fixture"),
                                                bytes_of(catalog),
                                                7,
                                                static_cast<std::uint32_t>(catalog.size()),
                                                0,
                                                0};
        accepted(khaoz_tiles_begin_catalog(document.token, 1, &info, &refusal));
        accepted(khaoz_tiles_load_catalog_source(document.token, 0, &source, &info, &refusal));
        accepted(khaoz_tiles_finish_catalog(document.token, &info, &refusal));
        context.expected_binding = info.binding;
        khaoz_worldstore_lease_info held{};
        REQUIRE(khaoz_worldstore_lease_current(document.token, &held) == KHAOZ_OK);
        lease.token = held.lease;
    }
};

} // namespace

TEST_SUITE("tiles_handover_readers") {
    TEST_CASE("AHandedOverWorldHasTheIdentityOfItsFiles") {
        auto input = sample_world();
        // A catalog file cannot hold the null surface slot that the sample asks the other readers about.
        if (!input.catalog)
            throw std::logic_error("The fixture requires a catalog");
        auto& surfaces = input.catalog->archetypes.front().walk_surfaces;
        if (!surfaces)
            throw std::logic_error("The fixture requires walk surfaces");
        surfaces->erase(surfaces->begin());
        test::handover_document document;
        const auto world = document.prepare_world(input);
        const file_world files(input);
        const auto cases = unloaded_cases(input.header);
        const auto identity = [&](khaoz_worldstore_token lease, const khaoz_tiles_read_context& context,
                                  std::uint32_t kind) {
            khaoz_tiles_digest256 digest{};
            khaoz_tiles_refusal refusal{};
            REQUIRE(khaoz_tiles_read_identity(lease, &context, kind, cases.data(),
                                              static_cast<std::uint32_t>(cases.size()), &digest, &refusal) == KHAOZ_OK);
            REQUIRE_FALSE(refusal.present);
            return std::to_array(digest.bytes);
        };
        for (const auto kind : {KHAOZ_TILES_IDENTITY_WORLD, KHAOZ_TILES_IDENTITY_COMBINED}) {
            CAPTURE(kind);
            const auto value = static_cast<std::uint32_t>(kind);
            CHECK(identity(world.lease.token, world.context, value) ==
                  identity(files.lease.token, files.context, value));
        }
    }

    TEST_CASE("ReadersAgreeOnWholeSplitAndRetriedHandOvers") {
        struct reader {
            std::string_view name;
            void (*check)(const paired_versions&);
            bool catalog = false, resident = false;
        };
        const std::array readers{
            reader{"facts", compare_facts},
            reader{"admission", compare_admission},
            reader{"public membership and fields", compare_public_admission},
            reader{"world description", compare_description},
            reader{"height, ground, water, walk, reach, objects, materials, archetypes and cover", compare_channels,
                   true, true},
            reader{"interiors", compare_interiors, true},
            reader{"collision bake and rebake", compare_bakes, true, true},
            reader{"boxes", compare_boxes, true, true},
            reader{"physics rows", compare_physics, true, true},
            reader{"attached placement", compare_placement, true, true},
            reader{"walk queries", compare_walk_queries, true, true},
            reader{"clearance", compare_clearance, true},
            reader{"manifest file", compare_files},
            reader{"marker index", compare_marker_index},
            reader{"manifest rows", compare_manifest_rows},
            reader{"catalog rows", compare_catalog_rows},
            reader{"region rows", compare_region_rows, false, true},
            reader{"region files and all three identities", compare_identities},
        };
        const FpScope scope;
        auto bare = test::empty_world();
        bare.residents.push_back(test::empty_region(origin));
        auto strays = sample_world();
        strays.residents.back().objects.front().x = -1;
        for (const auto& input : {sample_world(), strays, bare, test::empty_world()}) {
            enum class form : std::uint8_t { single, split, retry };
            for (const auto mode : {form::single, form::split, form::retry}) {
                const bool split = mode == form::split;
                CAPTURE(split);
                CAPTURE(mode == form::retry);
                test::handover_document reference;
                test::handover_document other;
                if (mode == form::retry) {
                    auto previous = input;
                    previous.header.display_name = std::string("before retry");
                    if (!previous.residents.empty())
                        test::set_tile(previous.residents.front().planes.front().heights, 0, std::int16_t{73});
                    const auto shown = other.prepare_world(previous);
                    other.publish(shown);
                    const auto abandoned = other.prepare_world(input);
                    CHECK(other.abandon().generation == shown.snapshot->generation());
                    CHECK(other.writer().lease_newest().get() == shown.snapshot.get());
                    CHECK(abandoned.snapshot->generation() > shown.snapshot->generation());
                }
                const auto single = reference.prepare_world(input);
                reference.publish(single);
                const auto twin = other.prepare_world(input, split);
                CHECK(binding_of(*twin.snapshot) == twin.context.expected_binding);
                if (input.catalog) {
                    CHECK(state_of(*twin.snapshot, origin) == KHAOZ_TILES_RESIDENT);
                    CHECK(state_of(*twin.snapshot, known) == KHAOZ_TILES_UNLOADED);
                    CHECK(state_of(*twin.snapshot, {3, 7}) == KHAOZ_TILES_ABSENT);
                    requirement request{};
                    request.context = twin.context;
                    request.operation = KHAOZ_TILES_FIELDS;
                    request.layers = 1;
                    request.plane = input.header.plane_count;
                    const auto past_last = admit(*twin.snapshot, request);
                    CHECK(past_last.reason == KHAOZ_TILES_UNCOVERED_FIELD);
                    CHECK(past_last.field == "plane");
                }
                for (const auto& [name, check, needs_catalog, needs_resident] : readers) {
                    if ((needs_catalog && !input.catalog) || (needs_resident && input.residents.empty()))
                        continue;
                    CAPTURE(name);
                    if (needs_resident)
                        for (const auto& region : input.residents)
                            check({scope, single, twin, input, region.coord});
                    else
                        check({scope, single, twin, input, origin});
                }
                if (input.catalog) {
                    auto header = input.header;
                    header.display_name = std::string("edited");
                    test::handover_rows delta;
                    delta.set_header(header);
                    const auto edited = other.prepare(delta, static_cast<std::uint32_t>(input.residents.size()));
                    CHECK(edited.snapshot->generation() != twin.snapshot->generation());
                    CHECK(edited.context.expected_binding == twin.context.expected_binding);
                }
            }
        }
    }

    TEST_CASE("AWholeWorldDigestsARegionThatCannotBeSaved") {
        using namespace std::string_view_literals;
        auto input = test::empty_world();
        auto& region = input.residents.emplace_back(test::empty_region(origin));
        region.objects.push_back(test::stored_object("oak", {99, 0, 0}));
        region.markers.push_back({std::nullopt, 0, 0, 0, std::nullopt});
        test::handover_document document;
        const auto world = document.prepare_world(input);
        CHECK_FALSE(check_complete(*world.snapshot).reason);
        refusal_detail error;
        CHECK_THROWS_AS(static_cast<void>(write_region_file(*world.snapshot, origin, error)), write_refused);
        CHECK(error.reason == KHAOZ_TILES_REASON_REGION_OBJECT_OUTSIDE_BOUNDS);
        const auto file =
            R"({"rx":0,"rz":0,"planes":[null],"objects":[{"id":-9,"archetypeId":"oak","x":99,"z":0,"plane":0,"rotation":0}],"markers":[{"x":0,"z":0,"plane":0}]})"sv;
        CHECK(region_digest(*world.snapshot, origin) == sha256(std::as_bytes(std::span(file))));
        CHECK_FALSE(first_mismatch(*world.snapshot));
    }

    TEST_CASE("BrokenWholeWorldsKeepTheirOffendingKey") {
        struct broken {
            std::string_view name;
            void (*damage)(document&);
            block_key key;
        };
        constexpr auto edit = change_cause::edit;
        const std::array cases{
            broken{"geometry", [](document& owner) { owner.remove(tile_key(geometry_kind), edit); },
                   tile_key(geometry_kind)},
            broken{"missing order", [](document& owner) { owner.remove(tile_key(order_kind), edit); },
                   tile_key(order_kind)},
            broken{"short order",
                   [](document& owner) {
                       owner.draft<tile_block<std::vector<region_coord>>>(tile_key(order_kind), edit).value.pop_back();
                   },
                   tile_key(order_kind)},
            broken{"unloaded in order",
                   [](document& owner) {
                       auto& order =
                           owner.draft<tile_block<std::vector<region_coord>>>(tile_key(order_kind), edit).value;
                       order.back() = known;
                   },
                   tile_key(order_kind)},
            broken{"repeated order",
                   [](document& owner) {
                       auto& order =
                           owner.draft<tile_block<std::vector<region_coord>>>(tile_key(order_kind), edit).value;
                       order.back() = order.front();
                   },
                   tile_key(order_kind)},
            broken{
                "body under another key",
                [](document& owner) { owner.draft<region_block>(tile_key(region_kind, origin), edit).coord = known; },
                tile_key(region_kind, origin)},
            broken{"loaded and known",
                   [](document& owner) {
                       owner.draft<tile_block<source_hash>>(tile_key(source_kind, origin), edit).value.text =
                           std::string("abc");
                   },
                   tile_key(source_kind, origin)},
            broken{"spurious stray mark",
                   [](document& owner) { owner.draft<tile_block<stray_objects>>(tile_key(strays_kind), edit); },
                   tile_key(strays_kind)},
            broken{"unmarked stray",
                   [](document& owner) {
                       auto stray = test::empty_region(origin, 2);
                       stray.objects.push_back(test::stored_object("oak", {65, 0, 0}));
                       owner.draft<region_block>(tile_key(region_kind, origin), edit) = test::store_region(stray);
                   },
                   tile_key(strays_kind)},
            broken{"body under an indexed key",
                   [](document& owner) {
                       const auto base = owner.lease_newest();
                       auto indexed = tile_key(region_kind, origin);
                       indexed.index = 1;
                       owner.draft<region_block>(indexed, edit) = *find_region(*base, origin);
                   },
                   {tile_key(region_kind).area, region_kind, 0, 0, 1}},
        };
        for (const auto& [name, damage, key] : cases) {
            CAPTURE(name);
            test::handover_document document;
            const auto valid = document.prepare_world(sample_world());
            REQUIRE_FALSE(first_mismatch(*valid.snapshot));
            document.publish(valid);
            damage(document.writer());
            const auto snapshot = document.writer().publish();
            CHECK(first_mismatch(*snapshot) == key);
            const auto gap = check_complete(*snapshot);
            if (key == tile_key(source_kind, origin)) {
                CHECK(state_of(*snapshot, origin) == KHAOZ_TILES_RESIDENT);
                CHECK(std::ranges::count_if(loaded_regions(*snapshot),
                                            [](const auto entry) { return entry.coord() == origin; }) == 1);
                CHECK(std::ranges::none_of(known_regions(*snapshot),
                                           [](const auto entry) { return entry.coord() == origin; }));
            }
            if (key == tile_key(geometry_kind)) {
                CHECK(gap.reason == KHAOZ_TILES_INCOMPLETE_SCOPE);
                CHECK(gap.field == "geometry");
            } else if (key == tile_key(order_kind) || key.index != 0) {
                CHECK(gap.reason == KHAOZ_TILES_INCOMPLETE_SCOPE);
                CHECK(gap.field == "order");
            } else {
                CHECK_FALSE(gap.reason);
            }
        }
    }

    TEST_CASE("FileWritersRefuseAHandedOverWorldBeforeDrafting") {
        test::handover_document document;
        const auto publication = document.prepare_world(sample_world());
        const auto held = measure_blocks();
        const FpScope scope;
        auto& owner = document.writer();
        khaoz_tiles_publication_info info{};
        refusal_detail error;
        const auto lineage = publication.context.expected_lineage;
        REQUIRE(owner.publish(*publication.snapshot));
        const auto refuse = [&](std::string_view operation, const auto& write, khaoz_status expected) {
            CAPTURE(operation);
            error = {};
            CHECK(write() == expected);
            CHECK(error.admission_reason == KHAOZ_TILES_STALE_BASE);
            CHECK(owner.publish(*publication.snapshot));
            CHECK(owner.lease_current().get() == publication.snapshot.get());
            CHECK(measure_blocks() == held);
        };
        refuse(
            "manifest",
            [&] {
                return stage_manifest(owner, scope, lineage,
                                      {manifest_input_tag::original, R"({"formatVersion":1,"id":"w"})", "world.json"},
                                      info, error);
            },
            KHAOZ_ERROR_INVALID_ARGUMENT);
        refuse(
            "region",
            [&] {
                return stage_region(owner, scope, lineage, {R"({"rx":0,"rz":1,"planes":[null,null]})", "region", known},
                                    info, error);
            },
            KHAOZ_ERROR_INVALID_ARGUMENT);
        const catalog_request catalog_input{owner, lineage, info, error, true};
        refuse("begin catalog", [&] { return begin_catalog(catalog_input, 0); }, KHAOZ_ERROR_INVALID_ARGUMENT);
        refuse(
            "append catalog", [&] { return append_catalog(catalog_input, scope, 0, nullptr); },
            KHAOZ_ERROR_INVALID_ARGUMENT);
        refuse("finish catalog", [&] { return finish_catalog(catalog_input); }, KHAOZ_ERROR_INVALID_ARGUMENT);
    }
}
