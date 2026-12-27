#include "khaoz/khaoz_tiles.h"
#include "khaoz/khaoz_worldstore.h"
#include "tiles_patch_fixture.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/store/version.hpp"
#include "worlddata/tiles/admission.hpp"
#include "worlddata/tiles/region_source.hpp"
#include "worlddata/tiles/version_facts.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <memory>
#include <optional>
#include <ostream>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::patched_world;
using test::resident;

/// A step of a world in full. A patch can keep the regions that have not changed instead.
struct full_row {
    test::region_row row;
    bool changed = true;
};
struct world_step {
    std::string_view name;
    std::vector<full_row> rows;
    /// Known and not loaded.
    std::vector<std::int32_t> unloaded = {};
    khaoz_worldstore_change_cause order_cause = KHAOZ_WORLDSTORE_EDIT;
    std::optional<catalog_data> catalog = {};
};

manifest header_with(const std::vector<std::int32_t>& unloaded) {
    auto header = test::empty_world().header;
    auto& regions = header.regions.emplace();
    for (const auto rx : unloaded)
        regions.emplace_back(manifest_region{rx, 0, std::string("AbC")});
    return header;
}

/// Sends every step in full, and to two other documents with the unchanged regions kept, one for each kind of patch.
/// The kept versions come back.
std::vector<std::shared_ptr<const version>> check_kept_steps(const std::vector<world_step>& steps) {
    patched_world full(KHAOZ_TILES_TRUSTED_LIVE), kept(KHAOZ_TILES_TRUSTED_LIVE), shared(KHAOZ_TILES_SHARED_LIVE);
    std::vector<std::shared_ptr<const version>> versions;
    std::shared_ptr<const version> full_before, shared_before;
    for (const auto& step : steps) {
        CAPTURE(step.name);
        for (auto* world : {&full, &kept, &shared}) {
            world->clear();
            world->set_header(header_with(step.unloaded));
            world->desc.order_cause = static_cast<std::uint8_t>(step.order_cause);
            if (step.catalog)
                world->set_catalog(required_row(step.catalog));
            for (const auto& [row, changed] : step.rows)
                if (changed || world == &full)
                    world->add(row);
                else
                    world->add({row.region, KHAOZ_TILES_RETAIN, KHAOZ_TILES_KEEP, row.cause});
        }
        const auto full_now = full.publish(), kept_now = kept.publish(), shared_now = shared.publish();
        test::check_same_step(*full_now, *kept_now, full_before.get(),
                              versions.empty() ? nullptr : versions.back().get());
        test::check_same_step(*full_now, *shared_now, full_before.get(), shared_before.get());
        CHECK(full.info.binding == kept.info.binding);
        CHECK(first_mismatch(*kept_now) == std::nullopt);
        full_before = full_now;
        shared_before = shared_now;
        versions.push_back(kept_now);
    }
    return versions;
}

test::region_draft body_at(region_coord region, std::int16_t height, std::optional<std::int32_t> post = {}) {
    auto body = test::empty_region(region);
    body.planes.front().heights.emplace(4096, height);
    if (post)
        body.objects.emplace_back(test::stored_object("oak", {*post, 1, 0}));
    return body;
}

struct kept_fault {
    std::string_view name;
    std::function<void(patched_world&)> plant;
    /// The region that an admission refusal names, or none for an invalid argument.
    std::optional<std::int32_t> refused = {};
};

/// Region 0 is whole in the base, and region 1 has only its heights.
void publish_kept_base(patched_world& world) {
    auto partial = body_at({1, 0}, 2);
    partial.planes.front().coverage = 1;
    world.add(resident(body_at({0, 0}, 1), "a"));
    world.add(resident(partial));
    static_cast<void>(world.publish());
    world.clear();
    world.add({{0, 0}, KHAOZ_TILES_RETAIN});
    world.add(resident(partial));
}
} // namespace

TEST_SUITE("tiles_kept_regions") {
    TEST_CASE("AKeptRegionPublishesWhatAFullCopyPublishes") {
        SUBCASE("one change of each kind") {
            const auto a = resident(body_at({0, 0}, 1), "a"), b = resident(body_at({1, 0}, 2), "b"),
                       c = resident(body_at({2, 0}, 3));
            const auto edited = resident(body_at({0, 0}, 9), "edited");
            auto loaded = resident(body_at({3, 0}, 4), "d"), d = loaded;
            loaded.source = KHAOZ_TILES_REMOVE;
            // Neither cause of a region that did not change counts.
            loaded.cause = d.cause = KHAOZ_WORLDSTORE_RESIDENCY;
            const test::region_row unload{{1, 0}, KHAOZ_TILES_REMOVE, KHAOZ_TILES_UPSERT, KHAOZ_WORLDSTORE_RESIDENCY};
            const test::region_row removal{{2, 0}, KHAOZ_TILES_REMOVE};
            auto other_catalog = test::world_catalog();
            other_catalog.materials.front().color = std::string("#000000");
            const auto versions = check_kept_steps({
                {"the first publication", {{a}, {b}, {c}}, {3}, {}, test::world_catalog()},
                {"an edit", {{edited}, {b, false}, {c, false}}, {3}},
                {"a load", {{edited, false}, {b, false}, {c, false}, {loaded}}, {}, KHAOZ_WORLDSTORE_RESIDENCY},
                {"an unload", {{edited, false}, {c, false}, {d, false}, {unload}}, {1}, KHAOZ_WORLDSTORE_RESIDENCY},
                {"a delete", {{edited, false}, {d, false}, {removal}}, {1}},
                {"another order", {{d, false}, {edited, false}}, {1}, KHAOZ_WORLDSTORE_RESIDENCY},
                {"another catalog", {{d, false}, {edited, false}}, {1}, {}, other_catalog},
                {"no change", {{d, false}, {edited, false}}, {1}},
            });
            for (std::size_t i = 0; i < versions.size(); ++i)
                CHECK(versions[i]->generation() == std::min(i + 1, versions.size() - 1));
        }
        SUBCASE("two strays that go one after the other") {
            const auto a = resident(body_at({0, 0}, 1, 100)), b = resident(body_at({1, 0}, 2, 10)),
                       c = resident(body_at({2, 0}, 3, 130));
            const auto clean_a = resident(body_at({0, 0}, 1, 10)), clean_b = resident(body_at({1, 0}, 2, 100));
            const auto versions = check_kept_steps({
                {"both are there", {{a}, {b}, {c}}},
                {"the first one goes", {{clean_a}, {b, false}, {c, false}}},
                {"the last one goes", {{clean_a, false}, {clean_b}, {c, false}}},
                {"one comes back", {{a}, {clean_b, false}, {c, false}}},
            });
            std::vector<bool> marked;
            marked.reserve(versions.size());
            for (const auto& version : versions)
                marked.push_back(version->find(tile_key(strays_kind)) != nullptr);
            CHECK((marked == std::vector{true, true, false, true}));
        }
        SUBCASE("a region that was read from a file") {
            // A live patch never vouches for the file, whether it brings the region again or keeps it.
            for (const bool kept : {false, true}) {
                CAPTURE(kept);
                patched_world world(KHAOZ_TILES_TRUSTED_LIVE);
                world.add(resident(body_at({0, 0}, 1), "a"));
                static_cast<void>(world.publish());
                std::shared_ptr<document> writer;
                REQUIRE(acquire_document(world.owner.token, writer) == KHAOZ_OK);
                constexpr auto key = tile_key(region_kind);
                auto& state = writer->draft<admission_block>(tile_key(admission_kind), change_cause::edit).value;
                state.regions.at(key).verified_original = true;
                world.desc.expected_base = writer->publish()->generation();
                if (kept) {
                    world.clear();
                    world.add({{0, 0}, KHAOZ_TILES_RETAIN});
                }
                const auto snapshot = world.publish();
                const auto* admitted = admission_of(*snapshot);
                REQUIRE(admitted != nullptr);
                const auto& fields = admitted->regions.at(key);
                CHECK((fields.whole() && fields.canonical && !fields.verified_original));
            }
        }
    }

    TEST_CASE("AKeptRegionIsRefusedWhereItCannotBe") {
        const auto keep = [](patched_world& world, std::int32_t rx) { world.add({{rx, 0}, KHAOZ_TILES_RETAIN}); };
        const auto drafted_base = [](patched_world& world, auto draft) {
            std::shared_ptr<document> writer;
            REQUIRE(acquire_document(world.owner.token, writer) == KHAOZ_OK);
            draft(*writer);
            world.desc.expected_base = writer->publish()->generation();
        };
        const std::vector<kept_fault> faults{
            {"no such region in the base", [=](auto& world) { keep(world, 5); }, 5},
            {"a part of it in the base",
             [=](auto& world) {
                 world.clear();
                 keep(world, 0);
                 keep(world, 1);
             },
             1},
            {"a base that says nothing of it",
             [=](auto& world) {
                 world.clear();
                 world.add(resident(body_at({1, 0}, 2)));
                 world.desc.all_residents = world.desc.has_order_cause = 0;
                 static_cast<void>(world.publish());
                 world.desc.all_residents = world.desc.has_order_cause = 1;
                 keep(world, 0);
             },
             0},
            {"unloaded in the header", [](auto& world) { world.set_header(header_with({0})); }, 0},
            {"a source that nobody cleared",
             [=](auto& world) {
                 drafted_base(world, [](document& writer) {
                     writer.draft<tile_block<source_hash>>(tile_key(source_kind), change_cause::edit);
                 });
             },
             0},
            {"a patch of a part of the world",
             [](auto& world) { world.desc.all_residents = world.desc.has_order_cause = 0; }},
            {"named twice", [=](auto& world) { keep(world, 0); }},
            {"with a source action", [](auto& world) { world.regions.front().source_action = KHAOZ_TILES_REMOVE; }},
            {"with rows",
             [](auto& world) {
                 world.clear();
                 auto& row = world.add(resident(body_at({0, 0}, 1)));
                 row.action = KHAOZ_TILES_RETAIN;
                 row.planes = nullptr;
                 row.plane_count = 0;
                 world.add(resident(body_at({1, 0}, 2)));
             }},
            {"with canonical bytes",
             [](auto& world) {
                 world.regions.front().canonical = world.regions.back().rows;
                 world.regions.front().canonical_bytes = 1;
             }},
            {"out of order", [](auto& world) { std::swap(world.regions[0].ordinal, world.regions[1].ordinal); }},
            {"with an unknown cause",
             [](auto& world) { world.regions.front().cause = KHAOZ_WORLDSTORE_RESIDENCY + 1; }},
            {"an unknown action", [](auto& world) { world.add({{5, 0}}).action = KHAOZ_TILES_RETAIN + 1; }},
        };
        for (const auto tag : {KHAOZ_TILES_TRUSTED_LIVE, KHAOZ_TILES_SHARED_LIVE}) {
            CAPTURE(tag);
            {
                patched_world control(tag);
                publish_kept_base(control);
                CHECK(control.publish()->generation() == 1);
            }
            for (const auto& fault : faults) {
                CAPTURE(fault.name);
                patched_world world(tag);
                publish_kept_base(world);
                fault.plant(world);
                const auto base = world.current()->generation();
                CHECK(world.send() == (fault.refused ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT));
                CHECK((world.refusal.present != 0) == fault.refused.has_value());
                if (fault.refused) {
                    CHECK(world.refusal.reason == KHAOZ_TILES_INCOMPLETE_SCOPE);
                    CHECK(world.refusal.scalar_presence == KHAOZ_TILES_HAS_REGION);
                    CHECK(world.refusal.rx == *fault.refused);
                }
                CHECK(world.current()->generation() == base);
            }
            patched_world unpublished(tag);
            keep(unpublished, 0);
            CHECK(unpublished.send() == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(unpublished.current()->generation() == 0);
        }
    }
}
