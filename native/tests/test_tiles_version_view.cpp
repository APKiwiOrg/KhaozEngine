#include "common/fp_scope.hpp"
#include "tiles_bake_fixture.hpp"
#include "tiles_channel_rows.hpp"
#include "tiles_cover_fixture.hpp"
#include "tiles_version_twin.hpp"
#include "worlddata/tiles/catalog_copy.hpp"
#include "worlddata/tiles/clearance_plan.hpp"
#include "worlddata/tiles/clearance_query.hpp"
#include "worlddata/tiles/clearance_result.hpp"
#include "worlddata/tiles/collision_rebake.hpp"
#include "worlddata/tiles/format_copy.hpp"
#include "worlddata/tiles/manifest_write.hpp"
#include "worlddata/tiles/marker_index.hpp"
#include "worlddata/tiles/patch.hpp"
#include "worlddata/tiles/physics_rows.hpp"
#include "worlddata/tiles/region_write.hpp"
#include "worlddata/tiles/tile_identity.hpp"
#include "worlddata/tiles/walk_queries.hpp"

#include <algorithm>
#include <array>
#include <cstdint>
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
    const test::product_publication& patch;
    const test::product_publication& twin;
    khaoz_worldstore_token writer;
    region_coord region;

    template <class Reader> void compare(const Reader& read) const {
        const auto before = read(patch), after = read(twin);
        CHECK((before == after));
    }
};

auto point(vec3 value) { return std::array{value.x, value.y, value.z}; }
auto turn(quat value) { return std::array{value.x, value.y, value.z, value.w}; }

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
        product_outcome outcome;
        const auto view = product_view_of(*world.snapshot, product_need::catalog);
        const auto [held, archetype] = find_attached(view, worlds.region, 0, outcome);
        REQUIRE((held && archetype && !outcome.failed()));
        const auto placed = place(worlds.scope, *world.snapshot, {*archetype, borrowed(held)},
                                  region_origin(view, worlds.region), outcome);
        return std::tuple(outcome, placed.rotated_size, placed.yaw_radians, point(placed.anchor),
                          turn(placed.orientation), placed.local_to_world.rows);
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
        REQUIRE((plan && !outcome.failed()));
        std::vector<clearance_mesh_input> meshes(plan->resources.size());
        const auto checked = check_clearance(worlds.scope, *plan, meshes, {});
        const auto result = materialize_clearance_result(*plan, checked);
        return std::tuple(plan->rules.size(), plan->objects.size(), plan->resources.size(), result.issues.size(),
                          result.text_utf16le);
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
    worlds.compare([](const auto& world) { return manifest_rows_of(*world.snapshot); });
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
        CHECK(counts.canonical_valid == (world.snapshot == worlds.twin.snapshot ? 1U : 0U));
        return rows;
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
        return write_manifest_file(snapshot, saved_sources(snapshot), error);
    });
}

void compare_marker_index(const paired_versions& worlds) {
    worlds.compare([](const auto& world) {
        refusal_detail error;
        const auto rows = index_markers(*world.snapshot, {}, error);
        return fields_of(
            rows, [](const marker_ref& row) { return std::tuple(ordinal_key(row.name), row.x, row.z, row.plane); });
    });
}

version_lease with_legacy_digests(const paired_versions& worlds) {
    std::shared_ptr<document> owner;
    REQUIRE(acquire_document(worlds.writer, owner) == KHAOZ_OK);
    const auto& before = *worlds.patch.snapshot;
    constexpr auto cause = change_cause::edit;
    auto& state = owner->draft<admission_block>(tile_key(admission_kind), cause).value;
    for (const auto entry : loaded_regions(before)) {
        refusal_detail error;
        const auto bytes = write_region_file(before, entry.coord(), error);
        refusal_detail twin_error;
        CHECK(bytes == write_region_file(*worlds.twin.snapshot, entry.coord(), twin_error));
        const auto digest = sha256(std::as_bytes(std::span(bytes)));
        CHECK(region_digest(*worlds.twin.snapshot, entry.coord()) == digest);
        const auto* body = find_region(before, entry.coord());
        REQUIRE(body);
        owner->draft<tile_block<canonical_content>>(tile_key(canonical_kind, entry.coord()), cause).value = {
            body->generation(), digest};
        state.regions.at(entry.key).canonical = true;
    }
    return owner->publish();
}

void compare_identities(const paired_versions& worlds) {
    const auto canonical = with_legacy_digests(worlds);
    hash_cases unloaded;
    for (const auto entry : known_regions(*canonical))
        unloaded.emplace(std::pair(entry.key.z, entry.key.x), u"abc");
    CHECK(world_identity(worlds.scope, *canonical, unloaded) ==
          world_identity(worlds.scope, *worlds.twin.snapshot, unloaded));
    if (catalog(*canonical)) {
        CHECK(catalog_identity(worlds.scope, *canonical) == catalog_identity(worlds.scope, *worlds.twin.snapshot));
        CHECK(combined_identity(worlds.scope, *canonical, unloaded) ==
              combined_identity(worlds.scope, *worlds.twin.snapshot, unloaded));
    }
}

test::product_input sample_world() {
    auto input = test::complete_world();
    if (!input.catalog)
        throw std::logic_error("The fixture requires a catalog");
    auto& archetype = input.catalog->archetypes.front();
    archetype.collision_boxes = {catalog_box{-0.5F, 0.5F, 0.25F, 1.0F, -0.5F, 0.5F, 0.0F}};
    archetype.tags = manifest_text_rows{std::string("tree")};
    input.header.foliage_action = block_action::replace;
    input.header.foliage_layers = {test::cover::grass_on()};
    auto& resident = input.residents.back();
    resident.markers.push_back({std::string("gate"), 5, 6, 0, std::nullopt});
    return input;
}

} // namespace

TEST_SUITE("tiles_version_view") {
    TEST_CASE("ReadersAgreeOnAPatchAndItsWholeWorldTwin") {
        struct reader {
            std::string_view name;
            void (*check)(const paired_versions&);
            bool catalog = false, resident = false;
        };
        const std::array readers{
            reader{"facts", compare_facts},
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
            reader{"region rows", compare_region_rows, false, true},
            reader{"region files and all three identities", compare_identities},
        };
        const FpScope scope;
        auto bare = test::empty_world();
        bare.residents.push_back(test::empty_region(origin));
        for (const auto& input : {sample_world(), bare, test::empty_world()}) {
            test::product_document document;
            test::twin_document other;
            const auto patch = document.publish(input), twin = other.publish(input);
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
                check({scope, patch, twin, document.token(), origin});
            }
            if (input.catalog) {
                auto& owner = other.writer();
                owner.draft<tile_block<manifest>>(tile_key(manifest_kind), change_cause::edit).value.display_name =
                    std::string("edited");
                const auto edited = owner.publish();
                CHECK(edited->generation() != twin.snapshot->generation());
                CHECK(binding_of(*edited) == twin.context.expected_binding);
            }
        }
    }

    TEST_CASE("AWholeWorldDigestsARegionThatCannotBeSaved") {
        using namespace std::string_view_literals;
        auto input = test::empty_world();
        auto& region = input.residents.emplace_back(test::empty_region(origin));
        region.objects.push_back(test::stored_object("oak", {99, 0, 0}));
        region.markers.push_back({std::nullopt, 0, 0, 0, std::nullopt});
        test::twin_document document;
        const auto world = document.publish(input);
        test::product_document legacy;
        const auto patch = legacy.publish(input);
        const FpScope scope;
        compare_facts({scope, patch, world, legacy.token(), origin});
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
        };
        for (const auto& [name, damage, key] : cases) {
            CAPTURE(name);
            test::twin_document document;
            const auto valid = document.publish(sample_world());
            REQUIRE_FALSE(first_mismatch(*valid.snapshot));
            damage(document.writer());
            const auto snapshot = document.writer().publish();
            CHECK(first_mismatch(*snapshot) == key);
            if (key == tile_key(source_kind, origin))
                CHECK(state_of(*snapshot, origin) == KHAOZ_TILES_RESIDENT);
            if (key == tile_key(geometry_kind)) {
                const auto gap = check_complete(*snapshot);
                CHECK(gap.reason == KHAOZ_TILES_INCOMPLETE_SCOPE);
                CHECK(gap.field == "geometry");
            }
        }
    }

    TEST_CASE("LegacyWritersRefuseAWholeWorldBeforeDrafting") {
        test::twin_document document;
        const auto publication = document.publish(sample_world());
        const auto held = measure_blocks();
        const FpScope scope;
        auto& owner = document.writer();
        khaoz_tiles_publication_info info{};
        refusal_detail error;
        constexpr std::uint64_t lineage = 1;
        const auto refuse = [&](std::string_view operation, const auto& write, khaoz_status expected) {
            CAPTURE(operation);
            error = {};
            CHECK(write() == expected);
            CHECK(error.admission_reason == KHAOZ_TILES_STALE_BASE);
            CHECK(owner.publish(*publication.snapshot));
            CHECK(owner.lease_current().get() == publication.snapshot.get());
            CHECK(measure_blocks() == held);
        };
        khaoz_tiles_patch_desc patch{};
        patch.byte_size = sizeof(patch);
        patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        patch.expected_base = publication.snapshot->generation();
        patch.lineage = lineage;
        patch.prior_binding = publication.context.expected_binding;
        patch.tag = KHAOZ_TILES_TRUSTED_LIVE;
        refuse("patch", [&] { return apply_patch(owner, scope, {lineage, patch, info}, error); }, KHAOZ_OK);

        khaoz_tiles_canonical_desc canonical{};
        canonical.expected_lineage = lineage;
        refuse(
            "canonical", [&] { return set_canonical(owner, scope, lineage, *publication.snapshot, canonical, error); },
            KHAOZ_ERROR_INVALID_ARGUMENT);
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
