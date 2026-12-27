#include "khaoz/khaoz_terrain.h"
#include "tiles_handover_fixture.hpp"
#include "tiles_product_reads.hpp"
#include "worlddata/tiles/row_codec.hpp"
#include "worldstore_checks.hpp"

#include <array>
#include <barrier>
#include <exception>
#include <optional>
#include <ostream>
#include <stdexcept>
#include <string_view>
#include <thread>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;

constexpr region_coord home{0, 0}, east{1, 0}, north{0, 1}, south{0, -1};

const std::uint8_t* wire_bytes(const void* value) noexcept { return static_cast<const std::uint8_t*>(value); }

void check_refused(const khaoz_tiles_refusal& refusal, khaoz_tiles_admission_reason reason) {
    CHECK(refusal.present == 1);
    CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
    CHECK(refusal.has_reason == 1);
    CHECK(refusal.reason == static_cast<std::uint32_t>(reason));
    CHECK(refusal.detail == 0);
}

void refused_publish(const test::handover_document& document, const test::product_publication& offered,
                     khaoz_tiles_admission_reason reason) {
    const auto shown = document.writer().lease_current();
    const auto newest = document.writer().lease_newest();
    const auto blocks = measure_blocks();
    khaoz_tiles_refusal refusal{};
    CHECK(khaoz_tiles_publish_version(document.token(), offered.lease.token, &refusal) == KHAOZ_OK);
    check_refused(refusal, reason);
    CHECK(document.writer().lease_current().get() == shown.get());
    CHECK(document.writer().lease_newest().get() == newest.get());
    CHECK(measure_blocks() == blocks);
    std::shared_ptr<const version> retained;
    REQUIRE(acquire_leased_version(offered.lease.token, retained) == KHAOZ_OK);
    CHECK(retained == offered.snapshot);
}

test::region_draft height_at(region_coord coord, std::int16_t value) {
    auto region = test::empty_region(coord);
    region.planes.front().heights.emplace(4096, value);
    return region;
}

void check_older_writers(khaoz_worldstore_token token, const test::RetainedLease& shown) {
    constexpr std::string_view manifest_json = R"({"formatVersion":1,"id":"legacy"})";
    constexpr std::string_view region_json = R"({"rx":0,"rz":0,"planes":[null]})";
    constexpr std::string_view catalog_json = "{}";
    constexpr std::string_view manifest_path = "world.json", region_path = "r_0_0.json";
    constexpr auto abi = KHAOZ_NATIVE_ABI_VERSION;
    khaoz_tiles_publication_info info{};
    khaoz_tiles_refusal refusal{};
    const auto check = [&](std::string_view operation, auto call) {
        CAPTURE(operation);
        test::dirty(refusal, info);
        CHECK(call() == KHAOZ_OK);
        check_refused(refusal, KHAOZ_TILES_STALE_BASE);
        CHECK(info.generation == 0);
    };
    const khaoz_tiles_map_patch flags{sizeof(flags), abi, 0, 0, nullptr, nullptr, 0, 0, 1, 0};
    check("collision map", [&] { return khaoz_tiles_patch_collision_map(token, &flags, &info, &refusal); });
    const khaoz_tiles_manifest_desc header{sizeof(header),
                                           abi,
                                           wire_bytes(manifest_path.data()),
                                           wire_bytes(manifest_json.data()),
                                           static_cast<std::uint32_t>(manifest_path.size()),
                                           static_cast<std::uint32_t>(manifest_json.size()),
                                           KHAOZ_TILES_ORIGINAL,
                                           0};
    check("manifest", [&] { return khaoz_tiles_read_manifest(token, &header, &info, &refusal); });
    const khaoz_tiles_region_input body{sizeof(body),
                                        abi,
                                        wire_bytes(region_path.data()),
                                        wire_bytes(region_json.data()),
                                        static_cast<std::uint32_t>(region_path.size()),
                                        static_cast<std::uint32_t>(region_json.size()),
                                        {0, 0}};
    check("region", [&] { return khaoz_tiles_read_original_region(token, &body, &info, &refusal); });
    check("begin catalog", [&] { return khaoz_tiles_begin_catalog(token, 1, &info, &refusal); });
    const khaoz_tiles_catalog_source catalog_input{sizeof(catalog_input),
                                                   abi,
                                                   nullptr,
                                                   wire_bytes(catalog_json.data()),
                                                   0,
                                                   static_cast<std::uint32_t>(catalog_json.size()),
                                                   0,
                                                   0};
    check("load catalog", [&] { return khaoz_tiles_load_catalog_source(token, 0, &catalog_input, &info, &refusal); });
    check("finish catalog", [&] { return khaoz_tiles_finish_catalog(token, &info, &refusal); });
    khaoz_tiles_canonical_desc canonical{};
    canonical.byte_size = sizeof(canonical);
    canonical.abi_version = abi;
    canonical.lease = shown.token;
    canonical.canonical = {sizeof(canonical.canonical), abi, wire_bytes(region_json.data()),
                           static_cast<std::uint32_t>(region_json.size()), 0};
    test::dirty(refusal);
    CHECK(khaoz_tiles_set_canonical(token, &canonical, &refusal) == KHAOZ_OK);
    CHECK(refusal.present == 1);
    CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
    CHECK(refusal.reason == KHAOZ_TILES_STALE_BASE);
}

void check_terrain_refused(khaoz_worldstore_token token) {
    khaoz_terrain_config_desc config{};
    config.byte_size = sizeof(config);
    config.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    khaoz_terrain_sculpt_patch_desc sculpt{};
    sculpt.byte_size = sizeof(sculpt);
    sculpt.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    sculpt.cell_size = 1.0F;
    CHECK(khaoz_terrain_set_config(token, &config) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(khaoz_terrain_patch_sculpt(token, &sculpt) == KHAOZ_ERROR_INVALID_ARGUMENT);
}

void check_order_cause(const test::RetainedLease& before, const test::product_publication& after,
                       khaoz_worldstore_change_cause expected) {
    khaoz_worldstore_change_counts counts{};
    REQUIRE(khaoz_worldstore_read_changes(before.token, after.lease.token, nullptr, 0, &counts) ==
            KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    std::vector<khaoz_worldstore_change> changes(counts.required);
    REQUIRE(khaoz_worldstore_read_changes(before.token, after.lease.token, changes.data(), counts.required, &counts) ==
            KHAOZ_OK);
    const auto order = std::ranges::find_if(changes, [](const auto& row) {
        return row.key.area == tile_key(order_kind).area && row.key.kind == order_kind;
    });
    REQUIRE(order != changes.end());
    CHECK(order->cause == static_cast<std::uint8_t>(expected));
}

struct shown_read {
    std::uint64_t generation = 0;
    std::optional<std::int16_t> first, second;
};

void refused_prepare(const test::handover_document& document, const khaoz_tiles_publication_info& base,
                     std::uint32_t loaded) {
    test::handover_rows unchanged;
    const auto input = unchanged.records(base, loaded);
    const auto blocks = measure_blocks();
    const auto newest = document.writer().lease_newest();
    khaoz_tiles_publication_info info{};
    khaoz_worldstore_lease_info lease{};
    khaoz_tiles_refusal refusal{};
    CHECK(khaoz_tiles_prepare_version(document.token(), &input, &info, &lease, &refusal) == KHAOZ_OK);
    check_refused(refusal, KHAOZ_TILES_STALE_BASE);
    CHECK(test::all_zero(lease));
    CHECK(test::same_bytes(info, document.newest()));
    CHECK(document.writer().lease_newest().get() == newest.get());
    CHECK(measure_blocks() == blocks);
}

shown_read read_shown(khaoz_worldstore_token token) {
    khaoz_worldstore_lease_info info{};
    if (khaoz_worldstore_lease_current(token, &info) != KHAOZ_OK)
        throw std::runtime_error("Cannot lease the shown version");
    test::RetainedLease held;
    held.token = info.lease;
    std::shared_ptr<const version> snapshot;
    if (acquire_leased_version(held.token, snapshot) != KHAOZ_OK)
        throw std::runtime_error("Cannot read the shown lease");
    const auto get = [&](region_coord coord) -> std::optional<std::int16_t> {
        const auto* body = find_region(*snapshot, coord);
        return body ? std::optional(required_row(body->planes.front().heights).at(0)) : std::nullopt;
    };
    return {snapshot->generation(), get(home), get(east)};
}

} // namespace

TEST_SUITE("tiles_publication") {
    TEST_CASE("OnlyTheNewestLiveHandOverLeaseCanBeShown") {
        auto input = test::empty_world();
        input.residents.push_back(height_at(home, 11));
        test::handover_document document, other;
        const auto foreign = other.prepare_world(input);
        const auto first = document.prepare_world(input);
        REQUIRE(first.snapshot->generation() == foreign.snapshot->generation());
        refused_publish(document, foreign, KHAOZ_TILES_WRONG_LINEAGE);

        test::handover_rows more;
        more.add_loaded(height_at(east, 22));
        const auto newest = document.prepare(more, 2);
        refused_publish(document, first, KHAOZ_TILES_STALE_BASE);
        CHECK_FALSE(find_region(*first.snapshot, east));
        document.publish(newest);
        const auto shown = read_shown(document.token());
        CHECK(shown.generation == newest.snapshot->generation());
        CHECK(shown.first == 11);
        CHECK(shown.second == 22);
        document.publish(newest);
        CHECK(document.writer().lease_current().get() == newest.snapshot.get());

        test::OwnedWorldDocument files;
        const std::string_view path = "world.json", raw = R"({"formatVersion":1,"id":"file"})";
        const auto bytes = [](std::string_view text) {
            const void* data = text.data();
            return static_cast<const std::uint8_t*>(data);
        };
        const khaoz_tiles_manifest_desc header{sizeof(header),
                                               KHAOZ_NATIVE_ABI_VERSION,
                                               bytes(path),
                                               bytes(raw),
                                               static_cast<std::uint32_t>(path.size()),
                                               static_cast<std::uint32_t>(raw.size()),
                                               KHAOZ_TILES_ORIGINAL,
                                               0};
        khaoz_tiles_refusal refusal{};
        khaoz_tiles_publication_info info{};
        REQUIRE(khaoz_tiles_read_manifest(files.token, &header, &info, &refusal) == KHAOZ_OK);
        REQUIRE_FALSE(refusal.present);
        const test::product_publication old(files.token, info);
        CHECK(khaoz_tiles_publish_version(files.token, old.lease.token, &refusal) == KHAOZ_OK);
        check_refused(refusal, KHAOZ_TILES_WRONG_FAMILY);
        CHECK(read_shown(files.token).generation == old.snapshot->generation());
    }

    TEST_CASE("AReleasedLeaseCanOnlyBeRecoveredByAbandoning") {
        test::handover_document document;
        CHECK(test::all_zero(document.abandon()));
        const auto input = test::empty_world();
        auto prepared = document.prepare_world(input);
        const auto expired = prepared.lease.token;
        REQUIRE(prepared.lease.release() == KHAOZ_OK);
        khaoz_tiles_refusal refusal{};
        test::dirty(refusal);
        CHECK(khaoz_tiles_publish_version(document.token(), expired, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(test::all_zero(refusal));
        CHECK(document.writer().lease_current()->generation() == 0);
        CHECK(document.writer().lease_newest().get() == prepared.snapshot.get());
        CHECK(khaoz_tiles_abandon_versions(document.token(), nullptr) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(document.writer().lease_newest().get() == prepared.snapshot.get());
        CHECK(test::all_zero(document.abandon()));
        CHECK(test::all_zero(document.abandon()));
        CHECK_FALSE(document.writer().hidden_version_waits());
        const auto retry = document.prepare_world(input);
        CHECK(retry.snapshot->generation() > prepared.snapshot->generation());
        document.publish(retry);
        CHECK(document.abandon().generation == retry.snapshot->generation());
    }

    TEST_CASE("AbandonedVersionsKeepOnlyBlocksThatAReadStillHolds") {
        auto input = test::catalog_world({height_at(home, 11)});
        test::handover_document document;
        const auto base = document.prepare_world(input);
        document.publish(base);
        const auto shown_base = document.newest();
        const auto before = measure_blocks();
        auto catalogs = test::world_catalog();
        catalogs.archetypes.front().size_x += 1;
        auto add_region = [&](region_coord coord, std::uint32_t loaded) {
            test::handover_rows changes;
            changes.add_loaded(height_at(coord, 44));
            if (loaded == 2)
                changes.set_catalog(catalogs);
            return document.prepare(changes, loaded);
        };
        auto one = add_region(east, 2);
        auto two = add_region(north, 3);
        auto three = add_region(south, 4);
        refused_prepare(document, shown_base, 1);
        const auto abandoned_base = document.newest();
        CHECK(one.context.expected_binding != base.context.expected_binding);
        CHECK(one.context.expected_binding == three.context.expected_binding);
        const auto hidden = measure_blocks();
        const auto shown = document.abandon();
        CHECK(shown.generation == base.snapshot->generation());
        CHECK(shown.lineage == base.context.expected_lineage);
        CHECK(shown.binding == base.context.expected_binding);
        CHECK(measure_blocks() == hidden);
        refused_prepare(document, abandoned_base, 4);
        refused_publish(document, three, KHAOZ_TILES_STALE_BASE);
        REQUIRE(find_region(*three.snapshot, south));
        for (auto* answer : {&three, &two, &one}) {
            const auto held_blocks = measure_blocks().blocks;
            answer->snapshot.reset();
            REQUIRE(answer->lease.release() == KHAOZ_OK);
            CHECK(measure_blocks().blocks + 1 == held_blocks);
        }
        CHECK(measure_blocks() == before);
        const auto retried = add_region(east, 2);
        CHECK(retried.context.expected_binding > one.context.expected_binding);
        document.publish(retried);
        const auto head = document.writer().lease_current();
        CHECK(find_region(*head, home) == find_region(*base.snapshot, home));
    }

    TEST_CASE("OlderWritersRefuseBothFirstAndLaterHiddenVersions") {
        bool later = false;
        SUBCASE("first") {}
        SUBCASE("later") { later = true; }
        test::handover_document document;
        auto input = test::empty_world();
        input.residents.push_back(height_at(home, 11));
        auto first = document.prepare_world(input);
        if (later)
            document.publish(first);

        khaoz_worldstore_lease_info head{};
        REQUIRE(khaoz_worldstore_lease_current(document.token(), &head) == KHAOZ_OK);
        test::RetainedLease shown;
        shown.token = head.lease;
        const auto base = document.writer().lease_current();
        std::optional<test::handover_rows> change;
        if (later) {
            auto& rows = change.emplace();
            rows.add_loaded(height_at(east, 22));
        }
        const auto check = [&](const test::product_publication& hidden) {
            const auto blocks = measure_blocks();
            check_older_writers(document.token(), shown);
            check_terrain_refused(document.token());
            CHECK(document.writer().lease_current().get() == base.get());
            CHECK(document.writer().lease_newest().get() == hidden.snapshot.get());
            CHECK(measure_blocks() == blocks);
            document.publish(hidden);
            CHECK(document.writer().lease_current().get() == hidden.snapshot.get());
            check_terrain_refused(document.token());
            CHECK(document.writer().lease_current().get() == hidden.snapshot.get());
        };
        if (change)
            check(document.prepare(*change, 2));
        else
            check(first);
    }

    TEST_CASE("OmittedCatalogsStayAndAnEmptyViewClearsThemInTheHiddenVersion") {
        const auto input = test::complete_world();
        test::handover_document document;
        const auto original = document.prepare_world(input);
        document.publish(original);
        constexpr std::uint32_t loaded = 3;
        test::handover_rows omitted;
        const auto kept = document.prepare(omitted, loaded);
        REQUIRE(catalog(*kept.snapshot));
        CHECK(kept.context.expected_binding == original.context.expected_binding);
        CHECK(state_of(*kept.snapshot, home) == KHAOZ_TILES_RESIDENT);
        CHECK(state_of(*kept.snapshot, north) == KHAOZ_TILES_UNLOADED);

        test::handover_rows cleared;
        const khaoz_tiles_byte_view empty{sizeof(empty), KHAOZ_NATIVE_ABI_VERSION, nullptr, 0, 0};
        cleared.desc.catalogs = &empty;
        const auto hidden = document.prepare(cleared, loaded);
        CHECK_FALSE(catalog(*hidden.snapshot));
        CHECK(hidden.context.expected_binding == 0);
        CHECK(state_of(*hidden.snapshot, home) == KHAOZ_TILES_RESIDENT);
        CHECK(state_of(*hidden.snapshot, north) == KHAOZ_TILES_UNLOADED);
        CHECK(document.writer().lease_current().get() == original.snapshot.get());
        CHECK(catalog(*original.snapshot));
        document.publish(hidden);
        CHECK(document.writer().lease_current().get() == hidden.snapshot.get());
    }

    TEST_CASE("ResidentOrderUsesTheCauseOfArrivalsAndDepartures") {
        test::handover_document document;
        khaoz_worldstore_lease_info empty{};
        REQUIRE(khaoz_worldstore_lease_current(document.token(), &empty) == KHAOZ_OK);
        test::RetainedLease start;
        start.token = empty.lease;
        const auto first = document.prepare_world(test::empty_world());
        check_order_cause(start, first, KHAOZ_WORLDSTORE_RESIDENCY);

        test::handover_rows arrival;
        arrival.add_loaded(test::empty_region(home), true, KHAOZ_WORLDSTORE_RESIDENCY);
        arrival.add_loaded(test::empty_region(east), true, KHAOZ_WORLDSTORE_EDIT);
        const auto paired = document.prepare(arrival, 2);
        check_order_cause(first.lease, paired, KHAOZ_WORLDSTORE_EDIT);
        document.publish(paired);

        test::handover_rows renewed;
        renewed.add_loaded(test::empty_region(home), true, KHAOZ_WORLDSTORE_RESIDENCY);
        const auto reordered = document.prepare(renewed, 2);
        check_order_cause(paired.lease, reordered, KHAOZ_WORLDSTORE_RESIDENCY);
        const auto* order = tile_part<std::vector<region_coord>>(*reordered.snapshot, order_kind);
        REQUIRE(order);
        CHECK((*order == std::vector{east, home}));
    }

    TEST_CASE("AnAbandonedTileProductLeavesTheCacheAfterItsLastReader") {
        test::handover_document document;
        const auto input = test::catalog_world({height_at(home, 11)});
        const auto shown = document.prepare_world(input);
        document.publish(shown);
        tile_product_cache cache;
        const auto height = [&](const test::product_publication& world) {
            const auto request = test::channels::request_of(world.context, home, 0, tile_channel::Height);
            const auto read = test::channels::admitted_products(cache, version_lease(world.snapshot), request);
            REQUIRE(read.height);
            return read.height;
        };
        constexpr auto corner = 6 * height_channel::stride + 6;
        const auto visible = height(shown);
        std::weak_ptr<const height_channel> discarded;
        std::uint64_t abandoned_generation;
        {
            test::handover_rows change;
            change.add_loaded(height_at(home, 22), false);
            const auto hidden = document.prepare(change, 1);
            const auto product = height(hidden);
            CHECK(product->corners[corner].legacy.height_cm == 22);
            abandoned_generation = product->generation;
            discarded = product;
            CHECK(document.abandon().generation == shown.snapshot->generation());
            CHECK(height(shown) == visible);
            CHECK_FALSE(discarded.expired());
        }
        CHECK(discarded.expired());
        test::handover_rows change;
        change.add_loaded(height_at(home, 33), false);
        const auto next = document.prepare(change, 1);
        document.publish(next);
        const auto published = height(next);
        CHECK(published->generation > abandoned_generation);
        CHECK(published->corners[corner].legacy.height_cm == 33);
    }

    TEST_CASE("AKnownRegionWithoutAHashIsRefusedByIdentityAndSave") {
        test::handover_document document;
        test::handover_rows changes;
        changes.set_header(test::empty_world().header);
        changes.add_known({east.rx, east.rz, std::nullopt});
        const auto hidden = document.prepare(changes, 0);
        document.publish(hidden);
        CHECK(state_of(*hidden.snapshot, east) == KHAOZ_TILES_UNLOADED);

        khaoz_tiles_digest256 digest{};
        khaoz_tiles_refusal refusal{};
        const auto check_key = [&] {
            CHECK(refusal.present == 1);
            CHECK((refusal.scalar_presence & KHAOZ_TILES_HAS_REGION) != 0);
            CHECK(refusal.rx == east.rx);
            CHECK(refusal.rz == east.rz);
        };
        CHECK(khaoz_tiles_read_identity(hidden.lease.token, &hidden.context, KHAOZ_TILES_IDENTITY_WORLD, nullptr, 0,
                                        &digest, &refusal) == KHAOZ_OK);
        check_key();
        CHECK(refusal.family == KHAOZ_TILES_FAMILY_WORLD);
        CHECK(refusal.reason == KHAOZ_TILES_REASON_MANIFEST_REGION_HASH_MISSING);
        CHECK(test::all_zero(digest));

        row_codec::writer out;
        out.number(9, std::uint32_t{0});
        out.number(10, std::uint32_t{0});
        const auto encoded = out.finish();
        const khaoz_tiles_byte_view rows{sizeof(rows), KHAOZ_NATIVE_ABI_VERSION, wire_bytes(encoded.data()),
                                         static_cast<std::uint32_t>(encoded.size()), 0};
        khaoz_tiles_file_info info{};
        CHECK(khaoz_tiles_write_manifest(hidden.lease.token, &rows, nullptr, 0, &info, &refusal) == KHAOZ_OK);
        check_key();
        CHECK(refusal.family == KHAOZ_TILES_FAMILY_WRITE);
        CHECK(refusal.reason == KHAOZ_TILES_WRITE_REGION_HASH_MISSING);
        CHECK(info.required == 0);
    }

    TEST_CASE("LeasingTheShownVersionAcrossPreparePublishAndAbandonIsAtomic") {
        test::handover_document document;
        auto input = test::empty_world();
        input.residents = {height_at(home, 7), height_at(east, 7)};
        const auto first = document.prepare_world(input);
        document.publish(first);
        const auto rows_with = [](test::handover_rows& rows, std::int16_t height) {
            rows.add_loaded(height_at(home, height), false);
            rows.add_loaded(height_at(east, height), false);
        };
        test::handover_rows change, discarded;
        rows_with(change, 8);
        rows_with(discarded, 9);
        std::array<shown_read, 4> reads{};
        std::barrier phase(2);
        std::exception_ptr read_error;
        std::jthread renderer([&] {
            try {
                for (auto& read : reads) {
                    phase.arrive_and_wait();
                    read = read_shown(document.token());
                    phase.arrive_and_wait();
                }
            } catch (...) {
                read_error = std::current_exception();
                phase.arrive_and_drop();
            }
        });
        std::uint64_t published = 0;
        try {
            phase.arrive_and_wait();
            const auto next = document.prepare(change, 2);
            phase.arrive_and_wait();
            phase.arrive_and_wait();
            document.publish(next);
            published = next.snapshot->generation();
            phase.arrive_and_wait();
            phase.arrive_and_wait();
            const auto hidden = document.prepare(discarded, 2);
            CHECK(hidden.snapshot->generation() > published);
            phase.arrive_and_wait();
            phase.arrive_and_wait();
            CHECK(document.abandon().generation == published);
            phase.arrive_and_wait();
        } catch (...) {
            phase.arrive_and_drop();
            throw;
        }
        renderer.join();
        if (read_error)
            std::rethrow_exception(read_error);
        const auto original = first.snapshot->generation();
        CHECK(reads.at(0).generation == original);
        CHECK((reads.at(1).generation == original || reads.at(1).generation == published));
        CHECK(reads.at(2).generation == published);
        CHECK(reads.at(3).generation == published);
        for (const auto& read : reads) {
            CHECK(read.first == std::optional<std::int16_t>(read.generation == original ? 7 : 8));
            CHECK(read.second == read.first);
        }
    }
}
