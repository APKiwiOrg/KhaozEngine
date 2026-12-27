#include "fp_test_environment.hpp"
#include "tiles_handover_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "worlddata/tiles/region_rows.hpp"
#include "worldstore_checks.hpp"

#include <array>
#include <latch>
#include <ostream>
#include <thread>
#include <tuple>

namespace {

using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;

constexpr region_coord near_region{0, 0}, far_region{10, 4};

struct prepared_reply {
    khaoz_tiles_publication_info publication{};
    khaoz_worldstore_lease_info lease{};
    khaoz_tiles_refusal refusal{};

    ~prepared_reply() {
        if (lease.lease)
            khaoz_worldstore_release_lease(lease.lease);
        if (refusal.detail)
            khaoz_tiles_release_refusal(refusal.detail);
    }

    khaoz_status send(khaoz_worldstore_token token, const khaoz_tiles_handover* rows) {
        return khaoz_tiles_prepare_version(token, rows, &publication, &lease, &refusal);
    }
};

} // namespace

TEST_SUITE("tiles_handover_abi") {
    TEST_CASE("PrepareLeavesOverlappingInputAndOutputStorageUntouched") {
        test::handover_rows rows;
        rows.set_header(test::empty_world().header);
        rows.add_loaded(test::empty_region(near_region));
        auto request = rows.records({}, 1);
        alignas(8) std::array<std::uint16_t, 32> units{'a', 'b'};
        auto plane = *rows.regions.front().planes;
        rows.regions.front().planes = &plane;
        rows.header.id = {units.data(), 2, 1, {}};
        const auto text = encode_manifest_rows(test::empty_world().header);
        alignas(8) std::array<std::uint8_t, 512> bytes{};
        REQUIRE(text.size() <= bytes.size());
        std::ranges::copy(text, bytes.begin());
        const khaoz_tiles_byte_view part{sizeof(part), KHAOZ_NATIVE_ABI_VERSION, bytes.data(),
                                         static_cast<std::uint32_t>(text.size()), 0};
        request.index = &part;
        auto* storage = static_cast<void*>(&request);
        SUBCASE("header") { storage = &rows.header; }
        SUBCASE("header text") { storage = units.data(); }
        SUBCASE("region record") { storage = rows.regions.data(); }
        SUBCASE("plane block table") { storage = &plane; }
        SUBCASE("part bytes") { storage = bytes.data(); }
        constexpr auto width = sizeof(khaoz_tiles_publication_info);
        const std::span shared(static_cast<const std::byte*>(storage), width);
        const std::vector<std::byte> saved(shared.begin(), shared.end());
        test::handover_document document;
        khaoz_worldstore_lease_info lease{};
        khaoz_tiles_refusal refusal{};
        test::dirty(lease, refusal);
        CHECK(khaoz_tiles_prepare_version(document.token(), &request,
                                          static_cast<khaoz_tiles_publication_info*>(storage), &lease,
                                          &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(std::ranges::equal(saved, shared));
        CHECK(test::all_zero(lease));
        CHECK(test::all_zero(refusal));
        CHECK(document.writer().lease_newest()->generation() == 0);
    }

    TEST_CASE("AdmissionRestoresHostileControlsAndClearsDisjointFailures") {
        auto input = test::empty_world();
        input.residents.push_back(test::empty_region(near_region));
        test::handover_document document;
        const auto read = document.prepare_world(input);
        const test::RestoreFpEnvironment restore;
        test::set_upward_with_flush();
        const auto before = test::observe_fp();
        khaoz_tiles_requirement request{};
        request.byte_size = sizeof(request);
        request.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        request.context = read.context;
        request.operation = KHAOZ_TILES_FIELDS;
        request.layers = 1;
        khaoz_tiles_admission_result result{};
        khaoz_tiles_refusal refusal{};
        auto flags = test::seed_fp_exceptions();
        REQUIRE(khaoz_tiles_check_admission(read.lease.token, &request, &result, &refusal) == KHAOZ_OK);
        test::check_fp_unchanged(before, flags);
        CHECK(result.admitted == 1);
        void* context = &request.context;
        refusal.present = 0x52;
        flags = test::seed_fp_exceptions();
        CHECK(khaoz_tiles_check_admission(read.lease.token, &request,
                                          static_cast<khaoz_tiles_admission_result*>(context),
                                          &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        test::check_fp_unchanged(before, flags);
        CHECK(request.context.expected_lineage == read.context.expected_lineage);
        CHECK(refusal.present == 0);
        --request.context.abi_version;
        flags = test::seed_fp_exceptions();
        CHECK(khaoz_tiles_check_admission(read.lease.token, &request, &result, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
        test::check_fp_unchanged(before, flags);
        CHECK(result.admitted == 0);
        CHECK(refusal.detail == 0);
    }

    TEST_CASE("AFieldRefusalKeepsZeroRegionAndPlaneIdentifiers") {
        auto input = test::empty_world();
        input.residents.push_back(test::empty_region(near_region));
        test::product_document document;
        const auto valid = document.publish(input);
        khaoz_tiles_requirement request{};
        request.byte_size = sizeof(request);
        request.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        request.context = valid.context;
        request.operation = KHAOZ_TILES_FIELDS;
        request.layers = 1;
        khaoz_tiles_admission_result result{};
        khaoz_tiles_refusal refusal{};
        REQUIRE(khaoz_tiles_check_admission(valid.lease.token, &request, &result, &refusal) == KHAOZ_OK);
        REQUIRE(result.admitted == 1);

        input.residents.front().planes.clear();
        const auto invalid = document.publish_drafted(input);
        REQUIRE(khaoz_tiles_check_admission(invalid.lease.token, &request, &result, &refusal) == KHAOZ_OK);
        CHECK(test::all_zero(result));
        CHECK(refusal.present == 1);
        CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
        CHECK(refusal.has_reason == 1);
        CHECK(refusal.reason == KHAOZ_TILES_UNCOVERED_FIELD);
        CHECK(refusal.scalar_presence == (KHAOZ_TILES_HAS_REGION | KHAOZ_TILES_HAS_PLANE));
        CHECK(refusal.rx == 0);
        CHECK(refusal.rz == 0);
        CHECK(refusal.plane == 0);
        REQUIRE(refusal.detail != 0);
        CHECK(khaoz_tiles_release_refusal(refusal.detail) == KHAOZ_OK);
    }

    TEST_CASE("ConcurrentBlockReleaseLeavesPrepareWholeOrRefused") {
        const auto start = measure_blocks();
        {
            test::handover_document document;
            test::handover_rows rows;
            rows.set_header(test::empty_world().header);
            rows.add_loaded(test::empty_region(near_region));
            const auto shown = document.prepare(rows, 1);
            document.publish(shown);

            test::handover_rows incoming;
            constexpr std::int32_t arrivals = 8;
            for (std::int32_t x = 1; x <= arrivals; ++x) {
                auto region = test::empty_region({x, 0});
                region.planes.front().heights.emplace(4096, static_cast<std::int16_t>(x));
                region.planes.front().settings.emplace(4096, static_cast<std::uint8_t>(x));
                incoming.add_loaded(region);
            }
            const auto request = incoming.records(document.newest(), arrivals + 1);
            std::latch begin{2};
            std::jthread release([&] {
                begin.arrive_and_wait();
                for (auto& item : incoming.layers)
                    static_cast<void>(item.release());
            });
            begin.arrive_and_wait();
            prepared_reply response;
            const auto status = response.send(document.token(), &request);
            release.join();
            CHECK(document.writer().lease_current().get() == shown.snapshot.get());
            REQUIRE((status == KHAOZ_OK || status == KHAOZ_ERROR_STALE_HANDLE));
            if (status == KHAOZ_OK) {
                REQUIRE_FALSE(response.refusal.present);
                std::shared_ptr<const version> held;
                REQUIRE(acquire_leased_version(response.lease.lease, held) == KHAOZ_OK);
                CHECK(document.writer().lease_newest().get() == held.get());
                CHECK(held->generation() == response.lease.generation);
                CHECK(std::ranges::distance(loaded_regions(*held)) == arrivals + 1);
                for (std::int32_t x = 1; x <= arrivals; ++x) {
                    const auto* region = find_region(*held, {x, 0});
                    REQUIRE(region);
                    const auto& plane = region->planes.front();
                    CHECK(std::ranges::count(required_row(plane.heights), x) == 4096);
                    CHECK(std::ranges::count(required_row(plane.settings), x) == 4096);
                }
                const auto count = static_cast<std::size_t>(arrivals);
                const auto blocks = count * 2;
                const auto bytes = count * 4096U * 3U;
                CHECK((measure_blocks() ==
                       block_usage{start.blocks + blocks, start.bytes + bytes, start.holders + blocks}));
            } else {
                CHECK(response.lease.lease == 0);
                CHECK(response.publication.generation == 0);
                CHECK(document.writer().lease_newest().get() == shown.snapshot.get());
                CHECK(measure_blocks() == start);
            }
        }
        CHECK(measure_blocks() == start);
    }

    TEST_CASE("AWrongWidthOnTheLastPlaneRefusesBothEditsAndAllowsRetry") {
        auto input = test::empty_world(2);
        input.residents = {test::empty_region(near_region, 2), test::empty_region(far_region, 2)};
        test::handover_document document;
        const auto shown = document.prepare_world(input);
        document.publish(shown);
        auto& good = input.residents.front().planes.front();
        good.heights.emplace(4096, std::int16_t{5});
        auto& other = input.residents.back().planes.back();
        other.heights.emplace(4096, std::int16_t{19});
        other.settings.emplace(4096, std::uint8_t{7});
        test::handover_rows edit;
        for (const auto& body : input.residents)
            edit.add_loaded(body, false);
        auto last = edit.regions.back();
        std::array planes{last.planes[0], last.planes[1]};
        auto slots = std::span(planes.back().layers);
        SUBCASE("a byte block instead of shorts") { slots.front() = slots.back(); }
        SUBCASE("a short block instead of bytes") { slots.back() = slots.front(); }
        last.planes = planes.data();
        const std::array rows{edit.regions.front(), last};
        auto invalid = edit.records(document.newest(), 2);
        invalid.regions = rows.data();
        const auto start = measure_blocks();
        prepared_reply response;
        CHECK(response.send(document.token(), &invalid) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(response.lease.lease == 0);
        CHECK(response.publication.generation == 0);
        CHECK(document.writer().lease_current().get() == shown.snapshot.get());
        CHECK(document.writer().lease_newest().get() == shown.snapshot.get());
        CHECK(measure_blocks() == start);
        const auto retry = document.prepare(edit, 2);
        for (const auto& authored : input.residents) {
            const auto* body = find_region(*retry.snapshot, authored.coord);
            REQUIRE(body);
            CHECK(same_region_rows(*body, test::store_region(authored)));
        }
    }

    TEST_CASE("BootstrapRefusalsLeaveNoVersionOrNewBlockHolder") {
        const auto input = test::empty_world();
        test::handover_rows rows;
        rows.set_header(input.header);
        auto authored = test::empty_region(near_region);
        authored.planes.front().heights.emplace(4096, std::int16_t{41});
        authored.markers.push_back({std::string("gate"), 0, 0, 0, std::nullopt});
        rows.add_loaded(authored);
        test::handover_document document;
        const auto valid = rows.records({}, 1);
        auto invalid = valid;
        const auto* argument = &invalid;
        auto token = document.token();
        khaoz_status expected = KHAOZ_ERROR_INVALID_ARGUMENT;
        test::RetainedLease retained;
        test::owned_marker_block wrong_block;
        const std::array<std::int16_t, 1> height{5};
        test::owned_layer short_block{std::span<const std::int16_t>(height)};
        auto plane = std::span(valid.regions->planes, valid.regions->plane_count).front();
        auto row = *valid.regions;
        row.planes = &plane;
        invalid.regions = &row;
        std::array duplicate{row, row};
        khaoz_tiles_byte_view wrong_view{0, KHAOZ_NATIVE_ABI_VERSION, nullptr, 0, 0};
        bool leased = true;

        SUBCASE("Null records") { argument = nullptr; }
        SUBCASE("Null lease output") { leased = false; }
        SUBCASE("Wrong size") { --invalid.byte_size; }
        SUBCASE("Wrong ABI") {
            ++invalid.abi_version;
            expected = KHAOZ_ERROR_UNSUPPORTED;
        }
        SUBCASE("Unsized part") { invalid.foliage = &wrong_view; }
        SUBCASE("Missing initial header") { invalid.header = nullptr; }
        SUBCASE("Disagreeing loaded count") { ++invalid.loaded_count; }
        SUBCASE("Same region twice") {
            invalid.regions = duplicate.data();
            invalid.region_count = invalid.loaded_count = 2;
        }
        SUBCASE("One loaded and one known at the same coordinate") {
            auto& known_row = duplicate.back();
            known_row.state = KHAOZ_TILES_REGION_KNOWN;
            known_row.arrived = 0;
            known_row.planes = nullptr;
            known_row.plane_count = 0;
            known_row.markers = 0;
            invalid.regions = duplicate.data();
            invalid.region_count = 2;
        }
        SUBCASE("Loaded without arriving") { row.arrived = 0; }
        SUBCASE("A row token in a layer slot") { std::span(plane.layers).front() = wrong_block.token; }
        SUBCASE("A short layer") { std::span(plane.layers).front() = short_block.token; }
        SUBCASE("A released layer token") {
            std::span(plane.layers).front() = short_block.token;
            REQUIRE(short_block.release() == KHAOZ_OK);
            expected = KHAOZ_ERROR_STALE_HANDLE;
        }
        SUBCASE("A layer token in a list slot") { row.objects = std::span(plane.layers).front(); }
        SUBCASE("A lease in place of a document token") {
            khaoz_worldstore_lease_info visible{};
            REQUIRE(khaoz_worldstore_lease_current(token, &visible) == KHAOZ_OK);
            retained.token = visible.lease;
            token = retained.token;
            expected = KHAOZ_ERROR_WRONG_KIND;
        }
        const auto blocks = measure_blocks();
        const auto before = document.writer().lease_current();
        prepared_reply response;
        const auto status = khaoz_tiles_prepare_version(token, argument, &response.publication,
                                                        leased ? &response.lease : nullptr, &response.refusal);
        CHECK(status == expected);
        CHECK(response.lease.lease == 0);
        CHECK(response.publication.generation == 0);
        CHECK(document.writer().lease_newest().get() == before.get());
        CHECK(document.writer().publish(*before));
        CHECK(measure_blocks() == blocks);
        const auto after = document.prepare(rows, 1);
        CHECK(required_row(find_region(*after.snapshot, near_region)->planes.front().heights).at(0) == 41);
    }

    TEST_CASE("HiddenBaseRefusalsNameTheNewestAndPreserveItForRetry") {
        auto input = test::empty_world();
        input.residents = {test::empty_region(near_region), test::empty_region(far_region)};
        test::handover_document document;
        REQUIRE(document.writer().lease_current()->generation() == 0);
        const auto base = document.prepare_world(input);
        test::handover_rows edit;
        edit.set_header(input.header);
        auto amended = input.residents.front();
        test::set_tile(amended.planes.front().overlay, 68, 7);
        edit.add_loaded(amended, false);
        const auto valid = edit.records(document.newest(), 2);
        auto invalid = valid;
        const auto* argument = &invalid;
        khaoz_tiles_world_header geometry = edit.header;
        std::uint32_t reason = KHAOZ_TILES_STALE_BASE;
        bool stale = true;
        bool wrong_planes = false;
        SUBCASE("A second first hand-over") {
            invalid.base = 0;
            invalid.lineage = 0;
        }
        SUBCASE("Wrong lineage") {
            ++invalid.lineage;
            reason = KHAOZ_TILES_WRONG_LINEAGE;
            stale = false;
        }
        SUBCASE("The only resident sent has the new plane count") {
            auto new_region = amended;
            new_region.planes.emplace_back();
            edit.regions.clear();
            edit.add_loaded(new_region, false);
            geometry.plane_count = 2;
            invalid = edit.records(document.newest(), 2);
            invalid.header = &geometry;
            reason = KHAOZ_TILES_REASON_REGION_PLANE_COUNT_MISMATCH;
            stale = false;
            wrong_planes = true;
        }
        const auto unchanged = measure_blocks();
        prepared_reply response;
        CHECK(response.send(document.token(), argument) == KHAOZ_OK);
        REQUIRE(response.refusal.present == 1);
        CHECK(response.refusal.reason == reason);
        CHECK(response.lease.lease == 0);
        CHECK(response.publication.generation == (stale ? base.snapshot->generation() : 0));
        if (stale)
            CHECK(response.publication.lineage == base.context.expected_lineage);
        if (wrong_planes) {
            CHECK(response.refusal.family == KHAOZ_TILES_FAMILY_WORLD);
            CHECK(response.refusal.rx == far_region.rx);
            CHECK(response.refusal.rz == far_region.rz);
        }
        CHECK(document.writer().lease_current()->generation() == 0);
        CHECK(document.writer().lease_newest().get() == base.snapshot.get());
        CHECK(measure_blocks() == unchanged);
        CHECK_FALSE(find_region(*base.snapshot, near_region)->planes.front().overlay);
        if (wrong_planes) {
            edit.regions.clear();
            edit.add_loaded(amended, false);
        }
        const auto retried = document.prepare(edit, 2);
        CHECK(required_row(find_region(*retried.snapshot, near_region)->planes.front().overlay).at(68) == 7);
    }

    TEST_CASE("AValidMapDocumentAndAnExpiredDocumentHaveDistinctRefusals") {
        test::OwnedWorldDocument map;
        khaoz_tiles_map_patch patch{};
        patch.byte_size = sizeof(patch);
        patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        patch.plane_count = 1;
        prepared_reply published;
        REQUIRE(khaoz_tiles_patch_collision_map(map.token, &patch, &published.publication, &published.refusal) ==
                KHAOZ_OK);
        REQUIRE_FALSE(published.refusal.present);
        const auto before = published.publication.generation;
        test::handover_rows rows;
        rows.set_header(test::empty_world().header);
        const auto handover = rows.records({}, 0);
        prepared_reply rejected;
        REQUIRE(rejected.send(map.token, &handover) == KHAOZ_OK);
        test::check_reason(rejected.refusal, KHAOZ_TILES_WRONG_FAMILY);
        khaoz_worldstore_lease_info visible{};
        REQUIRE(khaoz_worldstore_lease_current(map.token, &visible) == KHAOZ_OK);
        test::RetainedLease reader;
        reader.token = visible.lease;
        CHECK(visible.generation == before);
        const auto expired = std::exchange(map.token, 0);
        REQUIRE(khaoz_worldstore_destroy_document(expired) == KHAOZ_OK);
        prepared_reply retry;
        CHECK(retry.send(expired, &handover) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(retry.lease.lease == 0);
        std::shared_ptr<const version> held;
        REQUIRE(acquire_leased_version(reader.token, held) == KHAOZ_OK);
        CHECK(held->generation() == before);
    }

    TEST_CASE("KnownHashUnitsSurviveTheHandOverAndUseTheSuppliedCase") {
        constexpr std::uint16_t isolated = 0xd800;
        const std::array<std::uint16_t, 2> raw{'A', isolated}, lower{'a', isolated};
        auto input = test::empty_world();
        input.header.regions = {
            manifest_region{far_region.rx, far_region.rz, std::u16string{u'A', static_cast<char16_t>(isolated)}}};
        test::handover_document handover;
        const auto held = handover.prepare_world(input);
        input.header.regions = {
            manifest_region{far_region.rx, far_region.rz, std::u16string{u'A', static_cast<char16_t>(isolated)}},
            manifest_region{0, 0, std::string("AbC")}};
        const auto next = handover.prepare_world(input);
        CHECK(state_of(*next.snapshot, {}) == KHAOZ_TILES_UNLOADED);
        CHECK(state_of(*held.snapshot, {}) == KHAOZ_TILES_ABSENT);
        const khaoz_tiles_hash_case hash{
            {far_region.rx, far_region.rz}, raw.data(), lower.data(), static_cast<std::uint32_t>(raw.size()), 1};
        const auto read = [&](const test::product_publication& publication, const khaoz_tiles_hash_case& supplied) {
            khaoz_tiles_digest256 digest{};
            khaoz_tiles_refusal refusal{};
            REQUIRE(khaoz_tiles_read_identity(publication.lease.token, &publication.context, KHAOZ_TILES_IDENTITY_WORLD,
                                              &supplied, 1, &digest, &refusal) == KHAOZ_OK);
            if (refusal.detail)
                CHECK(khaoz_tiles_release_refusal(refusal.detail) == KHAOZ_OK);
            return std::tuple(std::to_array(digest.bytes), refusal.reason, refusal.rx, refusal.rz);
        };
        const auto [digest, accepted, rx, rz] = read(held, hash);
        CHECK(accepted == 0);
        CHECK(std::ranges::any_of(digest, [](auto value) { return value != 0; }));
        auto another_lower = hash;
        another_lower.lower = raw.data();
        const auto [other_digest, other_reason, other_x, other_z] = read(held, another_lower);
        CHECK(other_reason == 0);
        CHECK(other_digest != digest);
        auto wrong = hash;
        wrong.raw = lower.data();
        const auto [rejected, reason, refused_x, refused_z] = read(held, wrong);
        CHECK(reason == KHAOZ_TILES_HASH_CASE_MISMATCH);
        CHECK(refused_x == far_region.rx);
        CHECK(refused_z == far_region.rz);
        CHECK(std::ranges::all_of(rejected, [](auto value) { return value == 0; }));
        CHECK(read(held, hash) == std::tuple(digest, accepted, rx, rz));
    }
}
