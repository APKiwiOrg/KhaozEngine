#include "tiles_cover_fixture.hpp"
#include "tiles_handover_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_product_reads.hpp"
#include "tiles_region_rows.hpp"
#include "worlddata/tiles/format_copy.hpp"
#include "worlddata/tiles/region_source.hpp"

#include <array>
#include <bit>
#include <cstdint>
#include <deque>
#include <limits>
#include <ostream>
#include <random>
#include <span>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;
namespace channels = test::channels;

constexpr region_coord near_region{0, 0}, far_region{10, 0}, adjacent_region{1, 0};

auto generations_at(const test::product_publication& read, region_coord coord) {
    region_generations generations{};
    region_read_refusal refusal{};
    REQUIRE(read_region_generations(version_lease(read.snapshot),
                                    channels::request_of(read.context, coord, 0, channels::every_channel), generations,
                                    refusal) == KHAOZ_OK);
    return channels::generations_of(generations);
}

void check_channels(const channels::slot_values<std::uint64_t>& before,
                    const channels::slot_values<std::uint64_t>& after, std::uint32_t changed) {
    for (std::size_t i = 0; i < before.size(); ++i) {
        CAPTURE(channels::region_channels.at(i));
        CHECK((before.at(i) != after.at(i)) == ((channels::region_channels.at(i) & changed) != 0));
    }
}

auto copied_manifest(const test::product_publication& world) {
    khaoz_tiles_refusal refusal{};
    khaoz_tiles_manifest_counts counts{};
    khaoz_tiles_manifest_buffers buffers{};
    REQUIRE(khaoz_tiles_copy_manifest(world.lease.token, &buffers, &counts, &refusal) ==
            KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    std::string bytes(counts.rows_required, '\0');
    std::vector<std::uint8_t> flags(counts.loaded_required);
    void* data = bytes.data();
    buffers = {static_cast<std::uint8_t*>(data), flags.data(), counts.rows_required, counts.loaded_required};
    REQUIRE(khaoz_tiles_copy_manifest(world.lease.token, &buffers, &counts, &refusal) == KHAOZ_OK);
    manifest read;
    REQUIRE(decode_manifest_rows(bytes, read));
    return std::pair(std::move(read), std::move(flags));
}

auto ordered_members(const test::product_publication& world) {
    const auto [read, flags] = copied_manifest(world);
    const auto& rows = required_row(read.regions);
    REQUIRE(rows.size() == flags.size());
    std::vector<std::pair<region_coord, bool>> members;
    for (std::size_t i = 0; i < rows.size(); ++i) {
        const auto& region = required_row(rows.at(i));
        const bool loaded = flags.at(i) != 0;
        if (loaded)
            CHECK_FALSE(region.hash);
        members.emplace_back(region_coord{region.rx, region.rz}, loaded);
    }
    return members;
}

} // namespace

TEST_SUITE("tiles_handover") {
    TEST_CASE("RawHeaderAndDuplicateObjectRowsSurviveReadback") {
        auto input = test::empty_world();
        input.header.tile_size = -0.0F;
        auto& region = input.residents.emplace_back(test::empty_region(near_region));
        auto last = test::stored_object("oak", {17, 9, 0}, 5);
        last.tags.emplace();
        auto first = test::stored_object("oak", {2, 1, 0}, -1);
        first.tags.emplace();
        region.objects = {last, first};
        test::handover_document document;
        const auto read = document.prepare_world(input);
        const auto [header, flags] = copied_manifest(read);
        CHECK(std::bit_cast<std::uint32_t>(header.tile_size) == std::bit_cast<std::uint32_t>(input.header.tile_size));
        CHECK(flags == std::vector<std::uint8_t>{1});

        khaoz_tiles_region_counts counts{};
        khaoz_tiles_region_buffers buffers{};
        khaoz_tiles_refusal refusal{};
        const auto copy = [&] { return khaoz_tiles_read_region(read.lease.token, {}, &buffers, &counts, &refusal); };
        REQUIRE(copy() == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        std::vector<std::uint8_t> rows(counts.rows_required);
        buffers.rows = rows.data();
        buffers.row_capacity = counts.rows_required;
        REQUIRE(copy() == KHAOZ_OK);
        CHECK(counts.rows_written == rows.size());
        region_block decoded;
        std::uint64_t revision{};
        REQUIRE(decode_region_rows(std::string(rows.begin(), rows.end()), decoded, revision));
        REQUIRE(object_count(decoded) == region.objects.size());
        for (std::size_t slot = 0; slot < region.objects.size(); ++slot) {
            const auto object = borrowed(object_in(decoded, slot));
            CHECK(object.id == region.objects.at(slot).id);
            CHECK(object.x == region.objects.at(slot).x);
            CHECK(object.rotation == region.objects.at(slot).rotation);
            CHECK(static_cast<bool>(object.tags));
            CHECK(object.tags.size() == 0);
        }
        CHECK(same_region_rows(decoded, test::store_region(region)));
    }

    TEST_CASE("PartsOnlyInvalidateChannelsThatUseThem") {
        auto input = test::catalog_world(
            {test::empty_region(near_region), test::empty_region(far_region), test::empty_region(adjacent_region)});
        input.catalog = test::world_catalog();
        test::handover_document document;
        const auto base = document.prepare_world(input);
        auto near_stamps = generations_at(base, near_region);
        auto far_stamps = generations_at(base, far_region);
        auto binding = base.context.expected_binding;
        struct changed_channels {
            std::uint32_t nearby, distant;
        };
        const auto step = [&](std::string_view name, const test::handover_rows& rows, std::uint32_t loaded,
                              changed_channels channels_changed, bool catalog_changes = false) {
            CAPTURE(name);
            const auto next = document.prepare(rows, loaded);
            const auto next_near = generations_at(next, near_region), next_far = generations_at(next, far_region);
            check_channels(near_stamps, next_near, channels_changed.nearby);
            check_channels(far_stamps, next_far, channels_changed.distant);
            CHECK((next.context.expected_binding != binding) == catalog_changes);
            near_stamps = next_near;
            far_stamps = next_far;
            binding = next.context.expected_binding;
        };
        constexpr auto local = channels::every_channel & ~channels::catalog_channels;
        constexpr auto uses_catalog = channels::every_channel & ~(tile_channel::Height | tile_channel::Ground);
        auto& near = input.residents.front();
        SUBCASE("A tile, an object and a marker") {
            test::set_tile(near.planes.front().underlay, 13, 4);
            test::handover_rows tiles;
            const auto& tile_row = tiles.add_loaded(near, false);
            step("tile", tiles, 3, {local, 0});
            near.objects.push_back(test::stored_object("oak", {3, 2, 0}));
            test::handover_rows objects;
            auto& object_row = objects.add_loaded(near, false);
            object_row.planes = tile_row.planes;
            object_row.markers = tile_row.markers;
            step("object", objects, 3, {local, 0});
            near.markers.push_back({std::string("gate"), 4, 2, 0, std::nullopt});
            test::handover_rows markers;
            auto& marker_row = markers.add_loaded(near, false);
            marker_row.planes = object_row.planes;
            marker_row.objects = object_row.objects;
            step("marker", markers, 3, {local, 0});
        }
        SUBCASE("Names, equal headers, foliage, clearance and catalog bindings") {
            input.header.display_name = std::string("new name");
            test::handover_rows metadata;
            metadata.set_header(input.header);
            step("name", metadata, 3, {});
            const auto header = tile_part<manifest>(*document.writer().lease_newest(), manifest_kind);
            step("equal header", metadata, 3, {});
            CHECK(tile_part<manifest>(*document.writer().lease_newest(), manifest_kind) == header);
            ++input.header.next_object_id;
            metadata.set_header(input.header);
            step("next id alone", metadata, 3, {});
            input.header.foliage_layers = {test::cover::grass_on()};
            input.header.foliage_action = block_action::replace;
            test::handover_rows foliage;
            foliage.set_parts(input);
            step("foliage and equal catalog", foliage, 3, {channels::cover_channels, channels::cover_channels});
            input.header.clearance.emplace().mesh_root = std::string("mesh");
            input.header.clearance_action = block_action::replace;
            test::handover_rows clearance;
            clearance.set_parts(input);
            step("clearance", clearance, 3, {});
            input.catalog->materials.front().name = std::string("other soil");
            test::handover_rows catalogs;
            catalogs.set_catalog(input.catalog);
            step("different catalog", catalogs, 3, {uses_catalog, uses_catalog}, true);
        }
        SUBCASE("Unload, reload and removal") {
            test::handover_rows unload;
            unload.add_known({adjacent_region.rx, adjacent_region.rz, std::string("hash")}, KHAOZ_WORLDSTORE_RESIDENCY);
            step("unload", unload, 2, {local, 0});
            test::handover_rows load;
            load.add_loaded(input.residents.back(), true, KHAOZ_WORLDSTORE_RESIDENCY);
            step("load", load, 3, {local, 0});
            test::handover_rows remove;
            remove.add_state(adjacent_region, KHAOZ_TILES_REGION_GONE);
            step("remove", remove, 2, {local, 0});
        }
    }

    TEST_CASE("ManifestCopiesExposeMembershipAndArrivalOrder") {
        const auto input = test::catalog_world(
            {test::empty_region(near_region), test::empty_region(far_region), test::empty_region(adjacent_region)});
        test::handover_document document;
        const auto first = document.prepare_world(input);
        const auto loaded = [](region_coord coord) { return std::pair(coord, true); };
        test::handover_rows move;
        move.add_loaded(input.residents.front());
        auto moved = document.prepare(move, 3);
        CHECK(ordered_members(moved) == std::vector{loaded(far_region), loaded(adjacent_region), loaded(near_region)});
        auto stays = document.prepare(move, 3);
        CHECK(ordered_members(stays) == ordered_members(moved));
        CHECK(diff(*moved.snapshot, *stays.snapshot).empty());
        test::handover_rows depart;
        depart.add_known({adjacent_region.rx, adjacent_region.rz, std::string("hash")}, KHAOZ_WORLDSTORE_RESIDENCY);
        depart.add_state(far_region, KHAOZ_TILES_REGION_GONE);
        const auto left = document.prepare(depart, 1);
        CHECK(ordered_members(left) == std::vector{std::pair(adjacent_region, false), loaded(near_region)});
        test::handover_rows return_home;
        return_home.add_loaded(input.residents.back());
        const auto back = document.prepare(return_home, 2);
        CHECK(ordered_members(back) == std::vector{loaded(near_region), loaded(adjacent_region)});
        CHECK(ordered_members(first) == std::vector{loaded(near_region), loaded(far_region), loaded(adjacent_region)});
    }

    TEST_CASE("ResidentVersionsMatchAListThroughEditsAndAbandons") {
        struct model {
            std::vector<std::pair<region_coord, int16_t>> sorted;
            std::vector<region_coord> order;
        };
        const auto coord_of = [](int32_t slot) { return region_coord{slot / 12 - 6, slot % 12 - 6}; };
        const auto check_rows = [](const version& snapshot, const model& expected) {
            const auto order = order_of(snapshot);
            REQUIRE(order);
            CHECK(std::ranges::equal(*order, expected.order));
            const auto entries = tile_entries(snapshot, region_kind);
            REQUIRE(entries.size() == expected.sorted.size());
            auto entry = entries.begin();
            for (const auto& [coord, value] : expected.sorted) {
                CHECK(entry->key == tile_key(region_kind, coord));
                const auto* body = find_region(snapshot, coord);
                REQUIRE(body);
                const auto& heights = body->planes.front().heights;
                CHECK((heights ? (*heights)[0] : 0) == value);
                ++entry;
            }
        };

        test::handover_document document;
        auto input = test::empty_world();
        model visible;
        for (int32_t slot = 0; slot < 96; ++slot) {
            const auto coord = coord_of(slot);
            input.residents.push_back(test::empty_region(coord));
            visible.sorted.emplace_back(coord, 0);
            visible.order.push_back(coord);
        }
        const auto initial = document.prepare_world(input);
        document.publish(initial);
        std::vector<std::pair<std::shared_ptr<const version>, model>> historical{{initial.snapshot, visible}};
        // NOLINTNEXTLINE(bugprone-random-generator-seed): replay the same edits and abandons on each platform.
        std::minstd_rand choices(372971);
        for (int16_t step = 1; step <= 160; ++step) {
            CAPTURE(step);
            const auto coord = coord_of(static_cast<int32_t>(choices() % 144U));
            auto next = visible;
            const auto position =
                std::ranges::lower_bound(next.sorted, tile_key(region_kind, coord), {},
                                         [](const auto& row) { return tile_key(region_kind, row.first); });
            const bool present = position != next.sorted.end() && position->first == coord;
            const bool depart = choices() % 4U == 0;
            test::handover_rows change;
            if (depart) {
                change.add_state(coord, KHAOZ_TILES_REGION_GONE);
                if (present) {
                    next.sorted.erase(position);
                    std::erase(next.order, coord);
                }
            } else {
                const bool arrived = !present || choices() % 4U == 0;
                if (present)
                    position->second = step;
                else
                    next.sorted.insert(position, {coord, step});
                if (arrived) {
                    std::erase(next.order, coord);
                    next.order.push_back(coord);
                }
                auto body = test::empty_region(coord);
                body.planes.front().heights.emplace(4096, step);
                change.add_loaded(body, arrived);
            }
            const auto before = document.writer().lease_current();
            const auto prepared = document.prepare(change, static_cast<uint32_t>(next.sorted.size()));
            check_rows(*prepared.snapshot, next);
            const auto changes = diff(*before, *prepared.snapshot);
            CHECK(std::ranges::is_sorted(changes, {}, &change_entry::key));
            const auto body = std::ranges::find(changes, tile_key(region_kind, coord), &change_entry::key);
            if (depart && !present) {
                CHECK(body == changes.end());
            } else {
                REQUIRE(body != changes.end());
                CHECK(body->generation == prepared.snapshot->generation());
                CHECK(body->kind == (depart    ? change_kind::removed
                                     : present ? change_kind::changed
                                               : change_kind::added));
            }
            if (step % 11 == 0)
                historical.emplace_back(prepared.snapshot, next);
            if (choices() % 4U == 0) {
                CHECK(document.abandon().generation == before->generation());
                check_rows(*document.writer().lease_current(), visible);
            } else {
                document.publish(prepared);
                visible = std::move(next);
            }
        }
        REQUIRE(historical.size() > 1);
        for (const auto& [snapshot, rows] : historical)
            check_rows(*snapshot, rows);
    }

    TEST_CASE("AnIndexOnlyChangeTakesTheCauseOfItsRegionRows") {
        auto input = test::empty_world();
        input.residents = {test::empty_region(near_region), test::empty_region(adjacent_region)};
        test::handover_document document;
        const auto first = document.prepare_world(input);
        REQUIRE(document.writer().publish(*first.snapshot));
        test::handover_rows rows;
        rows.add_known({near_region.rx, near_region.rz, std::string("hash")}, KHAOZ_WORLDSTORE_RESIDENCY);
        auto& markers = input.header.markers.emplace();
        markers.emplace_back(manifest_marker{std::string("carried"), 0, 1, 0, std::nullopt});
        rows.set_index(input.header);
        const auto next = document.prepare(rows, 1);
        const auto changed = diff(*first.snapshot, *next.snapshot);
        const auto by_key = [&](tile_kind kind) {
            return std::ranges::find(changed, tile_key(kind), &change_entry::key);
        };
        const auto index = by_key(manifest_kind), order = by_key(order_kind);
        REQUIRE(index != changed.end());
        REQUIRE(order != changed.end());
        CHECK(index->cause == change_cause::residency);
        CHECK(order->cause == change_cause::residency);
        REQUIRE(document.writer().publish(*next.snapshot));
        test::handover_rows mixed;
        mixed.add_loaded(input.residents.front(), true, KHAOZ_WORLDSTORE_RESIDENCY);
        mixed.add_state(adjacent_region, KHAOZ_TILES_REGION_GONE);
        input.header.markers->clear();
        mixed.set_index(input.header);
        const auto edited = document.prepare(mixed, 1);
        const auto edits = diff(*next.snapshot, *edited.snapshot);
        for (const auto kind : {manifest_kind, order_kind}) {
            const auto change = std::ranges::find(edits, tile_key(kind), &change_entry::key);
            REQUIRE(change != edits.end());
            CHECK(change->cause == change_cause::edit);
        }
    }

    TEST_CASE("SharedBlocksKeepTheirDigestAndLosingTheLastStrayChangesReach") {
        auto input = test::catalog_world({test::empty_region(near_region), test::empty_region(far_region)});
        input.catalog = test::world_catalog();
        auto& near = input.residents.front();
        near.objects.push_back(test::stored_object("oak", {64, 2, 0}));
        test::handover_document document;
        test::handover_rows start;
        start.set_parts(input);
        start.add_loaded(near);
        start.add_loaded(input.residents.back());
        const auto first = document.prepare(start, 2);
        const auto digest = region_digest(*first.snapshot, near_region);
        start.regions.front().arrived = 0;
        start.regions.pop_back();
        start.desc.header = nullptr;
        const auto repeat = document.prepare(start, 2);
        CHECK(diff(*first.snapshot, *repeat.snapshot).empty());
        CHECK(region_digest(*repeat.snapshot, near_region) == digest);
        const auto distant = generations_at(repeat, far_region);
        test::handover_rows home;
        near.objects.front().x = 63;
        home.add_loaded(near, false);
        const auto fixed = document.prepare(home, 2);
        const auto changes = diff(*repeat.snapshot, *fixed.snapshot);
        const auto stray = std::ranges::find(changes, tile_key(strays_kind), &change_entry::key);
        REQUIRE(stray != changes.end());
        CHECK(stray->kind == change_kind::removed);
        CHECK(region_digest(*fixed.snapshot, near_region) != digest);
        const auto after = generations_at(fixed, far_region);
        constexpr auto affected = tile_channel::Reach | tile_channel::Cover | tile_channel::CoverFlat;
        for (std::size_t i = 0; i < distant.size(); ++i)
            if ((channels::region_channels.at(i) & affected) != 0)
                CHECK(after.at(i) != distant.at(i));
    }

    TEST_CASE("AStrayBesideAnotherOneStaysWhenOnlyItsGroundChanges") {
        auto input = test::catalog_world({test::empty_region(near_region), test::empty_region(far_region)});
        auto &near = input.residents.front(), &far = input.residents.back();
        near.objects.push_back(test::stored_object("oak", {64, 2, 0}));
        far.objects.push_back(test::stored_object("oak", {0, 2, 0}));
        test::handover_document document;
        test::handover_rows start;
        start.set_parts(input);
        start.add_loaded(near);
        start.add_loaded(far);
        const auto first = document.prepare(start, 2);
        REQUIRE(first.snapshot->find(tile_key(strays_kind)));
        test::handover_rows next;
        near.objects.front().x = 63;
        next.add_loaded(near, false);
        test::set_tile(far.planes.front().underlay, 13, 4);
        next.add_loaded(far, false).objects = start.regions.back().objects;
        CHECK(document.prepare(next, 2).snapshot->find(tile_key(strays_kind)));
    }

    TEST_CASE("CandidatesFollowThePlaceAndThePlaneOfEachObject") {
        constexpr auto lowest = std::numeric_limits<std::int32_t>::min();
        constexpr auto highest = std::numeric_limits<std::int32_t>::max();
        const auto row_of = [](std::int32_t tile) {
            return static_cast<std::int32_t>((std::int64_t{tile} - lowest) / region_edge + lowest / region_edge);
        };
        const region_coord first{row_of(lowest), row_of(lowest)}, last{row_of(highest), row_of(highest)};
        for (const auto coord : {near_region, first, last, region_coord{-1, 0}})
            for (const auto x :
                 {lowest, lowest + 63, lowest + 64, -65, -64, -1, 0, 63, 64, highest - 64, highest - 63, highest})
                for (const auto z : {lowest, -1, 0, highest})
                    for (const auto plane : {lowest, -1, 0, 1, 2, highest}) {
                        auto body = test::empty_region(coord, 2);
                        body.objects.push_back(test::stored_object("oak", {x, z, plane}));
                        const bool astray = row_of(x) != coord.rx || row_of(z) != coord.rz;
                        const bool outside = plane < 0 || plane > 1;
                        CAPTURE(coord.rx);
                        CAPTURE(x);
                        CAPTURE(z);
                        CAPTURE(plane);
                        CHECK(handover_candidates(store_region(std::move(body))) ==
                              ((astray ? stray_candidate : 0U) | (outside ? interior_candidate : 0U)));
                    }
        auto mixed = test::empty_region(near_region);
        for (const auto tile : {tile_coord{1, 1, 0}, tile_coord{64, 1, 0}, tile_coord{1, 1, 1}, tile_coord{2, 2, 0}})
            mixed.objects.push_back(test::stored_object("oak", tile));
        CHECK(handover_candidates(store_region(std::move(mixed))) == (stray_candidate | interior_candidate));
    }

    TEST_CASE("CandidatesStayWithTheObjectBlockUntilThePlaneCountChanges") {
        auto input = test::catalog_world({test::empty_region(near_region, 2)});
        input.catalog = test::world_catalog();
        input.catalog->archetypes.front().is_roof = true;
        auto& body = input.residents.front();
        body.objects.push_back(test::stored_object("oak", {2, 2, 1}));
        const auto key = tile_key(region_kind, near_region);
        test::handover_document document;
        khaoz_worldstore_token shared = 0;
        // The rows of a block live as long as the list that packed them.
        std::deque<test::handover_rows> sent;
        const auto hand_over = [&](bool same_objects) {
            auto& rows = sent.emplace_back();
            if (sent.size() == 1)
                rows.set_parts(input);
            else
                rows.set_header(input.header);
            auto& row = rows.add_loaded(body, sent.size() == 1);
            shared = row.objects = same_objects ? shared : row.objects;
            return document.prepare(rows, 1).snapshot;
        };
        const auto broken = [](const version& snapshot) {
            return first_without_interiors(product_view_of(snapshot, product_need::catalog)).has_value();
        };
        const auto first = hand_over(false);
        CHECK(first->candidates(key) == 0);
        CHECK_FALSE(broken(*first));

        test::set_tile(body.planes.front().underlay, 13, 4);
        CHECK(hand_over(true)->candidates(key) == 0);
        body.objects.front().x = 64;
        CHECK(hand_over(false)->candidates(key) == stray_candidate);
        test::set_tile(body.planes.front().underlay, 14, 4);
        CHECK(hand_over(true)->candidates(key) == stray_candidate);
        body.objects.front().x = 2;
        CHECK(hand_over(false)->candidates(key) == 0);

        input.header.plane_count = 1;
        body.planes.pop_back();
        const auto lower = hand_over(true);
        CHECK(lower->candidates(key) == interior_candidate);
        CHECK(broken(*lower));
        input.header.plane_count = 2;
        body.planes.emplace_back();
        const auto restored = hand_over(true);
        CHECK(restored->candidates(key) == 0);
        CHECK_FALSE(broken(*restored));
    }

    TEST_CASE("AStreamThatKeepsAPartLeavesItAndNoBytesClearIt") {
        auto input = test::complete_world();
        input.header.foliage_layers = {test::cover::grass_on()};
        input.header.foliage_action = block_action::replace;
        input.header.markers = {manifest_marker{std::string("gate"), 9, 70, 0, std::nullopt}};
        test::handover_document document;
        const auto base = document.prepare_world(input);
        const auto part = [](const test::product_publication& world, tile_kind kind) {
            return tile_part<manifest>(*world.snapshot, kind);
        };
        CHECK(required_row(part(base, manifest_kind)->find_marker("gate")).x == 9);
        REQUIRE(part(base, foliage_kind));
        REQUIRE(part(base, clearance_kind));

        auto kept = input.header;
        kept.foliage_layers.reset();
        kept.clearance.reset();
        kept.foliage_action = kept.clearance_action = block_action::keep;
        test::handover_rows keep;
        keep.set_index(kept);
        keep.desc.foliage = keep.desc.clearance = keep.desc.index;
        const auto same = document.prepare(keep, 3);
        for (const auto kind : {manifest_kind, foliage_kind, clearance_kind})
            CHECK(part(same, kind) == part(base, kind));

        const khaoz_tiles_byte_view nothing{sizeof(nothing), khaoz_native_abi_version(), nullptr, 0, 0};
        test::handover_rows clear;
        clear.desc.foliage = clear.desc.clearance = clear.desc.index = &nothing;
        const auto bare = document.prepare(clear, 3);
        CHECK_FALSE(part(bare, foliage_kind));
        CHECK_FALSE(part(bare, clearance_kind));
        CHECK(required_row(part(bare, manifest_kind)->markers).empty());
        CHECK_FALSE(part(bare, manifest_kind)->find_marker("gate"));
    }
}
