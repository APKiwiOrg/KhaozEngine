#include "tiles_patch_product_fixture.hpp"
#include "worlddata/tiles/version_facts.hpp"

#include "common/fp_scope.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_cover_fixture.hpp"
#include "tiles_filed_fixture.hpp"
#include "tiles_map_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_walk_fixture.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/store/product_cache.hpp"
#include "worlddata/tiles/catalog_copy.hpp"
#include "worlddata/tiles/product_read.hpp"
#include "worlddata/tiles/region_source.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <map>
#include <memory>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
using test::filed_world;
using test::patch_regions;
using test::region_change;
using test::stored_object;
using test::walk::deck;
using test::walk::slots;
using test::walk::walkable;

constexpr region_coord home{0, 0}, east{4, 0}, unloaded{0, 1};
/// Their origins wrap onto the one of the home region.
constexpr region_coord wrapped{67108864, 0}, wrapped_north{0, 67108864};
constexpr auto strays = tile_key(strays_kind);

std::shared_ptr<document> writer_of(const auto& world) {
    std::shared_ptr<document> writer;
    REQUIRE(acquire_document(world.token(), writer) == KHAOZ_OK);
    return writer;
}

struct gap {
    std::optional<khaoz_tiles_admission_reason> reason;
    std::string_view field;
    std::optional<region_coord> region;
    std::optional<std::int32_t> plane;

    bool operator==(const gap&) const = default;
};

/// What a world, a catalog and a clearance need meet, in that order.
using need_gaps = std::array<gap, 3>;

constexpr gap admitted{};
constexpr gap unselected{KHAOZ_TILES_CATALOG_UNAVAILABLE, {}, {}, {}};
constexpr gap misbound{KHAOZ_TILES_WRONG_BINDING, {}, {}, {}};

constexpr gap uncovered_scope(std::string_view field, std::optional<region_coord> region = {}) {
    return {KHAOZ_TILES_INCOMPLETE_SCOPE, field, region, {}};
}

constexpr need_gaps every_need(gap met) { return {met, met, met}; }

void check_answer(const version& snapshot, const khaoz_tiles_read_context& context, product_need need,
                  const gap& expected) {
    const auto check = admit_product(snapshot, context, need);
    CHECK((gap{check.reason, check.field, check.region, check.plane} == expected));
    CHECK(check.value.admitted == (expected.reason ? 0 : 1));
    CHECK(check.value.generation == (expected.reason ? 0 : snapshot.generation()));
}

/// Asks the head twice for every need, then once a version that shares every block and has proved nothing.
void check_needs(document& writer, const khaoz_tiles_read_context& context, const need_gaps& expected) {
    const auto snapshot = writer.lease_current();
    for (const auto need : {product_need::world, product_need::catalog, product_need::clearance}) {
        const auto index = static_cast<std::size_t>(need);
        CAPTURE(index);
        check_answer(*snapshot, context, need, expected.at(index));
        check_answer(*snapshot, context, need, expected.at(index));
        const auto untouched = writer.publish();
        check_answer(*untouched, context, need, expected.at(index));
    }
}

test::region_draft body_with_post(region_coord region, std::int32_t x) {
    auto body = test::empty_region(region);
    body.objects.emplace_back(stored_object("post", {x, 10, 0}));
    return body;
}

/// An empty region (0, 0), one post at the given X in region (4, 0), which runs from 256 to 319, and region (0, 1),
/// which is unloaded.
test::product_input post_world(std::int32_t x) {
    auto input = test::catalog_world({test::empty_region(home), body_with_post(east, x)},
                                     {walkable("post", {1, 1}, slots{deck(0.5F)})});
    input.header.regions.emplace().emplace_back(manifest_region{unloaded.rx, unloaded.rz, std::string("AbC")});
    return input;
}

/// The part of a world that a scoped patch names.
test::product_input scoped(test::product_input input, std::size_t resident) {
    input.residents = {input.residents.at(resident)};
    input.all_residents = input.header_covered = input.catalog_covered = false;
    return input;
}

/// The world of one publication and its only document.
template <class Document> struct fixture_world {
    Document document;
    test::product_publication publication;

    explicit fixture_world(const test::product_input& input) : publication(document.publish(input)) {}
    [[nodiscard]] const version& snapshot() const noexcept { return *publication.snapshot; }
};

using lone_world = fixture_world<test::product_document>;
using legacy_lone_world = fixture_world<test::legacy_product_document>;

/// Whether a version answers the same way twice and remembers the fact exactly when it holds.
bool is_proved(const test::product_input& input) {
    test::product_document document;
    const auto publication = document.publish_drafted(input);
    const bool readable = is_readable(*publication.snapshot);
    CHECK(is_readable(*publication.snapshot) == readable);
    CHECK(publication.snapshot->remembers(version_fact::readable) == readable);
    return readable;
}

/// Written apart from the decoder, which has to agree with it.
std::string utf8_of(char32_t scalar) {
    const auto lead = [&](std::uint32_t mark, std::uint32_t shift) {
        return static_cast<char>(mark | (static_cast<std::uint32_t>(scalar) >> shift));
    };
    const auto next = [&](std::uint32_t shift) {
        return static_cast<char>(0x80U | ((static_cast<std::uint32_t>(scalar) >> shift) & 0x3fU));
    };
    if (scalar < 0x80)
        return {lead(0, 0)};
    if (scalar < 0x800)
        return {lead(0xc0U, 6), next(0)};
    if (scalar < 0x10000)
        return {lead(0xe0U, 12), next(6), next(0)};
    return {lead(0xf0U, 18), next(12), next(6), next(0)};
}

} // namespace

TEST_SUITE("tiles_facts") {
    TEST_CASE("EveryRefusalKeepsItsReasonAndItsOrder") {
        SUBCASE("published worlds") {
            struct world_case {
                std::string_view name;
                test::product_input input;
                need_gaps expected;
            };
            const auto changed = [](auto edit) {
                auto input = test::complete_world();
                edit(input);
                return input;
            };
            constexpr need_gaps no_catalog{admitted, unselected, unselected};
            const std::vector<world_case> worlds{
                {"empty", test::empty_world(), no_catalog},
                {"complete", test::complete_world(), every_need(admitted)},
                {"stray object", post_world(10), every_need(admitted)},
                {"short layer", test::short_layer_world(), no_catalog},
                {"some residents", changed([](auto& input) { input.all_residents = false; }),
                 every_need(uncovered_scope("residents"))},
                {"no header", changed([](auto& input) { input.header_covered = false; }),
                 every_need(uncovered_scope("header"))},
                {"clearance not captured",
                 changed([](auto& input) {
                     input.header.clearance.reset();
                     input.header.clearance_action = block_action::keep;
                 }),
                 {admitted, admitted, uncovered_scope("clearance")}},
            };
            for (const auto& row : worlds) {
                CAPTURE(row.name);
                const legacy_lone_world world(row.input);
                check_needs(*writer_of(world.document), world.publication.context, row.expected);
            }
        }
        SUBCASE("versions drafted by hand") {
            const legacy_lone_world world(test::complete_world());
            const auto writer = writer_of(world.document);
            auto context = world.publication.context;
            const auto state = [&]() -> admission& {
                return writer->draft<admission_block>(tile_key(admission_kind), change_cause::edit).value;
            };
            state().clearance = false;
            ++context.expected_binding;
            writer->publish();
            check_needs(*writer, context, {admitted, misbound, misbound});

            state().regions.at(tile_key(region_kind, home)).planes.at(1) =
                static_cast<std::uint8_t>(unsigned{region_plane::full} & ~32U);
            writer->publish();
            check_needs(*writer, context, every_need({KHAOZ_TILES_UNCOVERED_FIELD, "settings", home, 1}));

            state().regions[tile_key(region_kind, {-2, 9})].membership = KHAOZ_TILES_UNKNOWN;
            writer->publish();
            check_needs(*writer, context, every_need(uncovered_scope("membership", region_coord{-2, 9})));

            writer->remove(tile_key(order_kind), change_cause::edit);
            writer->publish();
            check_needs(*writer, context, every_need(uncovered_scope("order")));
        }
        SUBCASE("a catalog that is read source by source") {
            filed_world world({home});
            world.install(home);
            constexpr need_gaps unfinished{admitted, unselected, unselected};
            check_needs(world.owner, world.context(), unfinished);
            REQUIRE(begin_catalog(world.catalog(), 1) == KHAOZ_OK);
            check_needs(world.owner, world.context(), unfinished);
            // Another attempt starts while the first one is still open.
            REQUIRE(begin_catalog(world.catalog(false), 1) == KHAOZ_OK);
            check_needs(world.owner, world.context(), unfinished);

            constexpr std::string_view text = R"({"materials":[{"id":2,"name":"soil","color":"#123456"}]})";
            world.append(text);
            check_needs(world.owner, world.context(), unfinished);
            REQUIRE(finish_catalog(world.catalog()) == KHAOZ_OK);
            const auto first = world.context();
            check_needs(world.owner, first, every_need(admitted));

            REQUIRE(begin_catalog(world.catalog(), 0) == KHAOZ_OK);
            check_needs(world.owner, world.context(), unfinished);
            REQUIRE(finish_catalog(world.catalog()) == KHAOZ_OK);
            check_needs(world.owner, world.context(), every_need(admitted));
            check_needs(world.owner, first, {admitted, misbound, misbound});
        }
        SUBCASE("a collision map") {
            test::exported_map map;
            map.publish(test::two_plane_map());
            std::shared_ptr<document> writer;
            REQUIRE(acquire_document(map.token(), writer) == KHAOZ_OK);
            check_needs(*writer, map.current().context, every_need({KHAOZ_TILES_WRONG_FAMILY, {}, {}, {}}));
        }
        SUBCASE("a version without a state") {
            const document empty;
            const auto snapshot = empty.lease_current();
            CHECK(check_complete(*snapshot).reason == KHAOZ_TILES_WRONG_FAMILY);
            CHECK((first_mismatch(*snapshot) == tile_key(admission_kind)));
        }
    }

    TEST_CASE("StraysFollowThePublishedState") {
        SUBCASE("whole hand-overs") {
            test::product_document world;
            // Another catalog would publish a version of its own.
            const auto publish_post = [&](std::int32_t x) {
                auto input = post_world(x);
                input.same_catalog = true;
                return world.publish(input).snapshot;
            };
            CHECK_FALSE(publish_post(256)->find(strays));
            const auto outside = publish_post(255);
            const auto* mark = outside->find(strays);
            REQUIRE(mark);
            CHECK(mark->generation() == outside->generation());
            CHECK_FALSE(first_mismatch(*outside));

            // The answer stays, so the block does too.
            CHECK((publish_post(255) == outside));
            const auto further = publish_post(10);
            CHECK(further->generation() != outside->generation());
            CHECK(further->find(strays) == mark);

            const auto back = publish_post(319);
            CHECK_FALSE(back->find(strays));
            CHECK(product_generation(std::span(&strays, 1), *back) == back->generation());
            CHECK_FALSE(first_mismatch(*back));

            CHECK(publish_post(320)->find(strays));
            auto deleted = post_world(320);
            deleted.residents.pop_back();
            CHECK_FALSE(world.publish(deleted).snapshot->find(strays));
        }
        SUBCASE("partial patches") {
            test::legacy_product_document world;
            CHECK_FALSE(world.publish(post_world(256)).snapshot->find(strays));
            const auto outside = world.publish(scoped(post_world(10), 1)).snapshot;
            const auto* mark = outside->find(strays);
            REQUIRE(mark);

            const auto writer = writer_of(world);
            auto raised = test::empty_region(home);
            raised.planes.front().heights.emplace(4096, std::int16_t{5});
            const auto other = patch_regions(*writer, {{home, KHAOZ_TILES_UPSERT, raised}});
            CHECK(other->generation() != outside->generation());
            CHECK(other->find(strays) == mark);

            // One named region takes over the only stray, and then both hold one.
            const region_change home_astray{home, KHAOZ_TILES_UPSERT, body_with_post(home, 100)};
            const region_change east_astray{east, KHAOZ_TILES_UPSERT, body_with_post(east, 10)};
            const region_change east_clean{east, KHAOZ_TILES_UPSERT, body_with_post(east, 256)};
            CHECK(patch_regions(*writer, {home_astray, east_clean})->find(strays) == mark);
            patch_regions(*writer, {east_astray});

            // A named region loses its stray while a body that is untouched, or named and kept, holds another.
            const auto untouched = patch_regions(*writer, {{home, KHAOZ_TILES_UPSERT, raised}});
            CHECK(untouched->find(strays) == mark);
            patch_regions(*writer, {home_astray});
            const auto kept = patch_regions(*writer, {{home, KHAOZ_TILES_REMOVE, {}}, {east, KHAOZ_TILES_KEEP, {}}});
            CHECK(kept->generation() != untouched->generation());
            CHECK(kept->find(strays) == mark);

            CHECK_FALSE(patch_regions(*writer, {east_clean})->find(strays));
            patch_regions(*writer, {east_astray});
            CHECK_FALSE(patch_regions(*writer, {{east, KHAOZ_TILES_REMOVE, {}}})->find(strays));
        }
        SUBCASE("a load and an edit give the change their cause") {
            test::handover_document world;
            const auto start = world.prepare_world(post_world(256));
            CHECK_FALSE(start.snapshot->find(strays));
            const auto cause_of = [&](const test::handover_rows& changes, std::uint32_t loaded) {
                const auto before = world.writer().lease_newest();
                const auto after = world.prepare(changes, loaded);
                const auto rows = diff(*before, *after.snapshot);
                const auto row = std::ranges::find(rows, strays, &change_entry::key);
                REQUIRE(row != rows.end());
                return row->cause;
            };
            const auto astray = body_with_post(home, 10'000);
            auto edited = test::empty_region(east);
            edited.planes.front().heights.emplace(4096, std::int16_t{5});
            test::handover_rows change;
            change.add_loaded(edited, false);
            change.add_loaded(astray, false, KHAOZ_WORLDSTORE_RESIDENCY);
            CHECK(cause_of(change, 2) == change_cause::residency);
            test::handover_rows remove;
            remove.add_state(home, KHAOZ_TILES_REGION_GONE);
            CHECK(cause_of(remove, 1) == change_cause::edit);
        }
        SUBCASE("regions from files") {
            filed_world world({home, wrapped_north, wrapped});
            world.install(home);
            CHECK_FALSE(world.owner.lease_current()->find(strays));
            world.install(wrapped);
            const auto filed = world.owner.lease_current();
            const auto* mark = filed->find(strays);
            REQUIRE(mark);
            CHECK(mark->generation() == filed->generation());
            CHECK_FALSE(first_mismatch(*filed));
            world.install(wrapped_north);
            CHECK(world.owner.lease_current()->find(strays) == mark);

            auto input = world.content();
            test::product_document live;
            CHECK(live.publish(input).snapshot->find(strays));
            std::erase_if(input.residents, [](const auto& row) { return row.coord != home; });
            const auto removed = live.publish(input);
            CHECK_FALSE(removed.snapshot->find(strays));
            CHECK(product_generation(std::span(&strays, 1), *removed.snapshot) == removed.snapshot->generation());
        }
    }

    TEST_CASE("AHandDraftedMismatchIsRefused") {
        const legacy_lone_world world(post_world(258));
        CHECK_FALSE(first_mismatch(world.snapshot()));
        const auto writer = writer_of(world.document);
        const auto set_post_x = [&](std::int32_t x) {
            auto& body = writer->draft<region_block>(tile_key(region_kind, east), change_cause::edit);
            auto changed = test::copy_region(body);
            REQUIRE(!changed.objects.empty());
            changed.objects.back().x = x;
            body = test::store_region(std::move(changed));
        };
        const auto regions = [&]() -> auto& {
            return writer->draft<admission_block>(tile_key(admission_kind), change_cause::edit).value.regions;
        };
        const auto check_mismatch = [&](std::optional<block_key> expected) {
            auto snapshot = writer->publish();
            CHECK((first_mismatch(*snapshot) == expected));
            CHECK((first_mismatch(*snapshot) == expected));
            CHECK(snapshot->remembers(version_fact::consistent) == !expected);
            return snapshot;
        };
        constexpr auto source = tile_key(source_kind, unloaded);
        constexpr auto body = tile_key(region_kind, east);

        SUBCASE("an object that moves in its body alone") {
            set_post_x(10);
            const auto moved = check_mismatch(strays);
            CHECK_FALSE(admit_product(*moved, world.publication.context, product_need::clearance).reason);
            set_post_x(258);
            check_mismatch({});
            writer->draft<tile_block<stray_objects>>(strays, change_cause::edit);
            check_mismatch(strays);
            set_post_x(10);
            check_mismatch({});
        }
        SUBCASE("an order that names a region twice") {
            const auto order = [&]() -> auto& {
                return writer->draft<tile_block<std::vector<region_coord>>>(tile_key(order_kind), change_cause::edit)
                    .value;
            };
            std::ranges::reverse(order());
            check_mismatch({});
            order().front() = order().back();
            check_mismatch(tile_key(order_kind));
            writer->draft<region_block>(body, change_cause::edit).coord = home;
            check_mismatch(body);
        }
        SUBCASE("a body that names another region") {
            writer->draft<region_block>(body, change_cause::edit).coord = home;
            check_mismatch(body);
            // The coordinate has to be the key itself, not another one with the same first tile.
            writer->draft<region_block>(body, change_cause::edit).coord = {east.rx + 67108864, east.rz};
            check_mismatch(body);
            writer->draft<region_block>(body, change_cause::edit).coord = east;
            check_mismatch({});
        }
        SUBCASE("an unloaded region that loses its entry") {
            regions().erase(tile_key(region_kind, unloaded));
            check_mismatch(source);
        }
        SUBCASE("an unloaded region that loses its source") {
            writer->remove(source, change_cause::edit);
            check_mismatch(source);
        }
        SUBCASE("sources on both sides of an entry without one") {
            regions()[tile_key(region_kind, {0, 3})].membership = KHAOZ_TILES_UNLOADED;
            check_mismatch(tile_key(source_kind, {0, 3}));
            writer->draft<tile_block<source_hash>>(tile_key(source_kind, {0, 2}), change_cause::edit);
            check_mismatch(tile_key(source_kind, {0, 2}));
            writer->remove(source, change_cause::edit);
            check_mismatch(source);
        }
        SUBCASE("an entry under a second key") {
            const auto plain = tile_key(region_kind, unloaded);
            auto second = plain;
            second.index = 1;
            const auto entry = regions().at(plain);
            regions().emplace(second, entry);
            check_mismatch(tile_key(admission_kind));
            regions().erase(second);
            check_mismatch({});
            regions().emplace(tile_key(canonical_kind, unloaded), entry);
            check_mismatch(tile_key(admission_kind));
            // A source comes before it, the strays block after it.
            set_post_x(10);
            check_mismatch(tile_key(admission_kind));
            writer->remove(source, change_cause::edit);
            check_mismatch(source);
        }
        SUBCASE("a lost source behind an entry under another key") {
            // The kind of the first key is lower, so the state lists it before every region.
            regions()[tile_key(geometry_kind, {9, 9})].membership = KHAOZ_TILES_UNLOADED;
            check_mismatch(tile_key(admission_kind));
            regions()[tile_key(region_kind, {-2, 0})].membership = KHAOZ_TILES_UNLOADED;
            check_mismatch(tile_key(source_kind, {-2, 0}));
        }
        SUBCASE("a body without a resident comes before every other block") {
            set_post_x(10);
            regions().erase(tile_key(region_kind, unloaded));
            regions().at(body).membership = KHAOZ_TILES_UNLOADED;
            check_mismatch(body);
        }

        SUBCASE("the same edits through the writer") {
            test::legacy_product_document written;
            static_cast<void>(written.publish(post_world(258)));
            auto edited = post_world(10);
            edited.header.regions.emplace();
            const auto snapshot = written.publish(edited).snapshot;
            CHECK_FALSE(
                (snapshot->find(source) || admission_of(*snapshot)->regions.contains(tile_key(region_kind, unloaded))));
            CHECK_FALSE(first_mismatch(*snapshot));
        }
    }

    TEST_CASE("AnOrderIsSearchedPastItsFirstMarks") {
        constexpr std::int32_t regions = 65537;
        const legacy_lone_world world(test::empty_world());
        const auto writer = writer_of(world.document);
        const auto order = [&]() -> auto& {
            return writer->draft<tile_block<std::vector<region_coord>>>(tile_key(order_kind), change_cause::edit).value;
        };
        auto& entries = writer->draft<admission_block>(tile_key(admission_kind), change_cause::edit).value.regions;
        for (std::int32_t x = 0; x < regions; ++x) {
            const region_coord region{x, 0};
            writer->draft<region_block>(tile_key(region_kind, region), change_cause::residency).coord = region;
            entries[tile_key(region_kind, region)].membership = KHAOZ_TILES_RESIDENT;
            order().push_back(region);
        }
        CHECK_FALSE(first_mismatch(*writer->publish()));
        order().front() = order().back();
        CHECK((first_mismatch(*writer->publish()) == tile_key(order_kind)));
    }

    TEST_CASE("AWorldIsReadableWithWholePlanesAndFullSlots") {
        constexpr std::size_t tile_count = 4096;
        const auto edited = [](auto edit) {
            auto input = test::complete_world();
            edit(input, input.residents.back());
            return input;
        };
        CHECK(is_proved(test::complete_world()));
        CHECK(is_proved(test::empty_world()));
        CHECK(is_proved(edited([](auto&, auto& body) { body.planes.back().overlay.emplace(tile_count + 1); })));
        // The world has two planes, so nobody can ask for a third.
        CHECK(is_proved(edited([](auto&, auto& body) { body.planes.emplace_back().settings.emplace(1); })));

        const auto unreadable = [&](auto edit) { CHECK_FALSE(is_proved(edited(edit))); };
        const auto shorten = [&](auto layer) {
            unreadable([layer](auto&, auto& body) { (body.planes.back().*layer).emplace(tile_count - 1); });
        };
        shorten(&region_plane::heights);
        shorten(&region_plane::underlay);
        shorten(&region_plane::overlay);
        shorten(&region_plane::overlay_shape);
        shorten(&region_plane::overlay_rotation);
        shorten(&region_plane::settings);
        unreadable([](auto& input, auto&) { input.header.plane_count = 3; });
        unreadable([](auto& input, auto&) { input.header.plane_count = -1; });
    }

    TEST_CASE("InteriorsNeedOtherValuesThanARegionDoes") {
        constexpr std::size_t tile_count = 4096;
        // The trees of this world are roofs. The edit gets region (0, 0), which stands between two others.
        const auto first_bad = [](auto edit) {
            auto input = test::complete_world();
            input.catalog.emplace(test::world_catalog()).archetypes.front().is_roof = true;
            edit(input, input.residents.back());
            test::product_document document;
            const auto publication = document.publish_drafted(input);
            const auto view = product_view_of(*publication.snapshot, product_need::catalog);
            const auto found = first_without_interiors(view);
            // A version remembers a proof, and a failed one runs again.
            CHECK((first_without_interiors(view) == found));
            CHECK(publication.snapshot->remembers(version_fact::interiors_sound) == !found.has_value());
            return found;
        };
        const auto check = [&](std::optional<region_coord> expected, auto edit) {
            CHECK((first_bad(edit) == (expected ? std::optional(tile_key(region_kind, *expected)) : std::nullopt)));
        };
        check({}, [](auto&, auto&) {});
        check({}, [](auto&, auto& body) { body.planes.back().overlay.emplace(1); });
        check({}, [](auto&, auto& body) { body.planes.back().heights.emplace(tile_count + 1); });
        check({}, [](auto&, auto& body) { body.planes.emplace_back().settings.emplace(1); });
        check({}, [](auto&, auto& body) { body.objects.emplace_back(stored_object("gone", {5, 5, 9})); });

        check(home, [](auto&, auto& body) { body.planes.back().heights.emplace(tile_count - 1); });
        check(home, [](auto&, auto& body) { body.planes.back().settings.emplace(tile_count - 1); });
        check(home, [](auto&, auto& body) { body.planes.back().settings.emplace(tile_count + 1); });
        check(home, [](auto&, auto& body) { body.planes.pop_back(); });
        check(home, [](auto&, auto& body) { body.objects.emplace_back(stored_object("oak", {5, 5, 2})); });
        check(home, [](auto&, auto& body) { body.objects.emplace_back(stored_object("oak", {5, 5, -1})); });
        // Every region lacks a plane, and the last row of the document comes second by key.
        check(region_coord{-1, 0}, [](auto& input, auto&) { input.header.plane_count = 3; });
        check(region_coord{-1, 0}, [](auto& input, auto&) { input.header.plane_count = -1; });
    }

    TEST_CASE("OneArchetypeOutsideTheBoundMakesTheWorldWide") {
        constexpr float infinite = std::numeric_limits<float>::infinity();
        constexpr float not_a_number = std::numeric_limits<float>::quiet_NaN();
        constexpr std::int32_t lowest = std::numeric_limits<std::int32_t>::min();
        const auto answer = [](const test::product_input& input) {
            const lone_world world(input);
            const auto& snapshot = world.snapshot();
            const khaoz::fp::FpScope scope;
            const auto compact = is_compact(scope, snapshot);
            CHECK((is_compact(scope, snapshot) == compact));
            CHECK(snapshot.remembers(version_fact::compact) == (compact == true));
            CHECK(snapshot.remembers(version_fact::wide) == (compact == false));
            return compact;
        };
        // A small archetype on either side, so no answer can come from the first or the last row alone.
        const auto with = [&](tile_dimensions size, std::optional<slots> surfaces, float tile_size = 1.0F) {
            const auto small = slots{deck(1.0F)};
            auto input = test::catalog_world(
                {test::empty_region(home)},
                {walkable("a", {1, 1}, small), walkable("b", size, std::move(surfaces)), walkable("c", {1, 1}, small)});
            input.header.tile_size = tile_size;
            return answer(input);
        };
        const auto reaching = [](float west) { return slots{catalog_surface{0.0F, west, 0.5F, -0.5F, 0.5F}}; };

        CHECK(with({1, 1}, {}) == true);
        CHECK(with({120, 1}, {}) == true);
        CHECK(with({121, 1}, {}) == false);
        CHECK(with({1, -120}, {}) == true);
        CHECK(with({1, -121}, {}) == false);
        CHECK(with({1, lowest}, {}) == false);

        // Half a tile of footprint and a radius rounded up to 61 tiles are inside. The next tile is not.
        CHECK(with({1, 1}, reaching(-60.9F)) == true);
        CHECK(with({1, 1}, reaching(-61.1F)) == false);
        CHECK(with({2, 1}, slots{catalog_surface{0.0F, 0.0F, 36.6F, -48.8F, 0.0F}}) == true);
        CHECK(with({4, 1}, slots{catalog_surface{0.0F, 0.0F, 36.6F, -48.8F, 0.0F}}) == false);
        CHECK(with({1, 1}, reaching(-60.9F), 0.5F) == false);
        CHECK(with({1, 1}, reaching(-61.1F), 2.0F) == true);
        CHECK(with({80, 1}, slots{deck(0.0F)}) == false);
        CHECK(with({1, 1}, reaching(-infinite)) == false);
        // Neither an empty slot nor a deck with its extents out of order becomes a valid row.
        CHECK(with({1, 1}, slots{std::nullopt, catalog_surface{0.0F, 900.0F, 0.5F, {}, {}}}) == true);
        CHECK(with({1, 1}, reaching(not_a_number)) == true);

        CHECK(with({1, 1}, {}, 0.001F) == true);
        CHECK(with({1, 1}, {}, 0.0009F) == false);
        CHECK(with({1, 1}, {}, 1000.0F) == true);
        CHECK(with({1, 1}, {}, 1000.5F) == false);
        CHECK(with({1, 1}, {}, -1.0F) == false);
        CHECK(with({1, 1}, {}, not_a_number) == false);

        CHECK((answer(test::empty_world()) == std::nullopt));
    }

    TEST_CASE("OneValueOutsideTheBoundMakesCoverWide") {
        constexpr float infinite = std::numeric_limits<float>::infinity();
        constexpr float not_a_number = std::numeric_limits<float>::quiet_NaN();
        constexpr std::int32_t lowest = std::numeric_limits<std::int32_t>::min();
        const auto answer = [](const test::product_input& input) {
            const lone_world world(input);
            const auto& snapshot = world.snapshot();
            const khaoz::fp::FpScope scope;
            const auto compact = is_cover_compact(scope, snapshot);
            CHECK((is_cover_compact(scope, snapshot) == compact));
            CHECK(snapshot.remembers(version_fact::cover_compact) == (compact == true));
            CHECK(snapshot.remembers(version_fact::cover_wide) == (compact == false));
            return compact;
        };
        struct reach {
            float clearance = 0.0F, tile_size = 1.0F;
        };
        // The archetype and the layer stand between two others, so no answer can come from the first or the last alone.
        const auto with = [&](tile_dimensions size, reach metres) {
            auto layer = test::cover::grass_on();
            auto input = test::cover::planted_world({home}, {layer, layer, layer});
            test::cover::layer_of(input, 1).door_clearance = metres.clearance;
            input.header.tile_size = metres.tile_size;
            input.catalog.emplace().archetypes = {walkable("a", {1, 1}, {}), walkable("b", size, {}),
                                                  walkable("c", {1, 1}, {})};
            return answer(input);
        };
        const auto above = [](float value) { return std::nextafter(value, std::numeric_limits<float>::infinity()); };

        CHECK(with({62, 1}, {}) == true);
        CHECK(with({63, 1}, {}) == false);
        CHECK(with({1, 62}, {}) == true);
        CHECK(with({1, 63}, {}) == false);
        CHECK(with({-62, -62}, {}) == true);
        CHECK(with({-63, 1}, {}) == false);
        CHECK(with({1, lowest}, {}) == false);

        // Half a side with the clearance in tiles.
        CHECK(with({2, 1}, {61.0F}) == true);
        CHECK(with({2, 1}, {above(61.0F)}) == false);
        CHECK(with({1, 1}, {61.5F}) == true);
        CHECK(with({1, 1}, {above(61.5F)}) == false);
        CHECK(with({62, 1}, {31.0F}) == true);
        CHECK(with({62, 1}, {above(31.0F)}) == false);
        CHECK(with({2, 1}, {30.5F, 0.5F}) == true);
        CHECK(with({2, 1}, {31.0F, 0.5F}) == false);
        CHECK(with({2, 1}, {122.0F, 2.0F}) == true);
        CHECK(with({1, 1}, {infinite}) == false);
        CHECK(with({1, 1}, {not_a_number}) == false);

        CHECK(with({1, 1}, {0.0F, 0.001F}) == true);
        CHECK(with({1, 1}, {0.0F, std::nextafter(0.001F, 0.0F)}) == false);
        CHECK(with({1, 1}, {0.0F, 1000.0F}) == true);
        CHECK(with({1, 1}, {0.0F, above(1000.0F)}) == false);
        CHECK(with({1, 1}, {0.0F, not_a_number}) == false);

        CHECK(answer(test::cover::planted_world({home}, {})) == true);
        CHECK((answer(test::empty_world()) == std::nullopt));
    }

    TEST_CASE("AUtf8KeyFindsWhatItsUtf16UnitsFind") {
        // One archetype for every unit below U+0900, for each lone surrogate and for the keys behind them.
        catalog_data rows;
        rows.archetypes.resize(3);
        const auto add = [&](std::u16string key) {
            const auto next = rows.archetype_index.size() % rows.archetypes.size();
            rows.archetype_index.emplace(std::move(key), next);
            return &rows.archetypes.at(next);
        };
        std::map<std::string, const catalog_archetype*> spelled{{"ab", add(u"ab")}};
        for (char16_t unit = 0; unit < 0x900; ++unit)
            spelled.emplace(utf8_of(unit), add({unit}));
        const std::vector<std::pair<char32_t, std::u16string>> scalars{
            {0xfff, u"\u0fff"},       {0x1000, u"\u1000"},      {0xcfff, u"\ucfff"},      {0xd7ff, u"\ud7ff"},
            {0xe000, u"\ue000"},      {0xf03f, u"\uf03f"},      {0xfffd, u"\ufffd"},      {0xffff, u"\uffff"},
            {0x10000, u"\U00010000"}, {0x1f3c0, u"\U0001f3c0"}, {0x3ffff, u"\U0003ffff"}, {0xfffff, u"\U000fffff"},
            {0x10ffff, u"\U0010ffff"}};
        for (const auto& [scalar, units] : scalars)
            spelled.emplace(utf8_of(scalar), add(units));
        // No UTF-8 stands for a lone surrogate, and an empty key finds nothing.
        for (char16_t unit = 0xd800; unit < 0xe000; ++unit)
            add({unit});
        add({});

        std::optional<std::string> first_difference;
        const auto compare = [&](const std::string& bytes) {
            const auto place = spelled.find(bytes);
            const auto* expected = place == spelled.end() ? nullptr : place->second;
            const auto units = ordinal_key(bytes);
            const auto* by_units = units ? find_archetype(rows, *units) : nullptr;
            if ((by_units != expected || find_archetype(rows, bytes) != expected) && !first_difference)
                first_difference = bytes;
        };
        for (const auto& [bytes, archetype] : spelled)
            compare(bytes);
        compare("");
        for (int lead = 0; lead < 256; ++lead) {
            compare({static_cast<char>(lead)});
            for (int next = 0; next < 256; ++next)
                compare({static_cast<char>(lead), static_cast<char>(next)});
        }
        constexpr std::array edges{0x61, 0x7f, 0x80, 0x8f, 0x90, 0x9f, 0xa0, 0xbd, 0xbf, 0xc0};
        for (int lead = 0xe0; lead < 256; ++lead)
            for (const auto second : edges)
                for (const auto third : edges) {
                    const std::string three{static_cast<char>(lead), static_cast<char>(second),
                                            static_cast<char>(third)};
                    compare(three);
                    for (const auto last : edges)
                        compare(three + static_cast<char>(last));
                }
        CHECK_FALSE(first_difference);

        CHECK((utf8_key{"ab"} == std::u16string_view(u"ab")));
        for (const auto* other : {u"", u"a", u"ac", u"abc"})
            CHECK_FALSE((utf8_key{"ab"} == std::u16string_view(other)));
    }

    TEST_CASE("AViewKeepsRegionsThatShareASlotApart") {
        auto input = test::empty_world();
        for (const region_coord region : {home, region_coord{0, 4}, region_coord{-4, 0}})
            input.residents.push_back(test::empty_region(region));
        auto& sources = input.header.regions.emplace();
        for (const region_coord region : {region_coord{4, 0}, region_coord{0, -4}})
            sources.emplace_back(manifest_region{region.rx, region.rz, std::string("AbC")});
        const lone_world world(input);
        const auto view = product_view_of(world.snapshot(), product_need::world);

        std::vector<region_coord> regions;
        for (const std::int32_t rz : {-4, 0, 1, 4})
            for (const std::int32_t rx : {-4, -1, 0, 4})
                regions.push_back({rx, rz});
        // Neighbours in the list displace each other, and the second pass meets what the first one left behind.
        for (int pass = 0; pass < 2; ++pass)
            for (const auto region : regions) {
                CAPTURE(region.rx);
                CAPTURE(region.rz);
                const bool resident =
                    std::ranges::any_of(input.residents, [&](const auto& row) { return row.coord == region; });
                const bool listed = std::ranges::any_of(
                    sources, [&](const auto& row) { return row && region == region_coord{row->rx, row->rz}; });
                const std::uint32_t known = resident ? KHAOZ_TILES_RESIDENT
                                            : listed ? KHAOZ_TILES_UNLOADED
                                                     : KHAOZ_TILES_ABSENT;
                for (int repeat = 0; repeat < 2; ++repeat) {
                    CHECK(view.resident(region) == find_region(world.snapshot(), region));
                    CHECK(view.membership(region) == known);
                }
            }
        CHECK(view.membership({4, 0}) == KHAOZ_TILES_UNLOADED);
    }
}
