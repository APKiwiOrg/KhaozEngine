#include "tiles_handover_fixture.hpp"
#include "tiles_patch_product_fixture.hpp"

#include <array>
#include <ostream>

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
        bool omit_lease = false;

        SUBCASE("Null records") { argument = nullptr; }
        SUBCASE("Null lease output") { omit_lease = true; }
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
        const auto status =
            omit_lease ? khaoz_tiles_prepare_version(token, argument, &response.publication, nullptr, &response.refusal)
                       : response.send(token, argument);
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
        test::legacy_product_document legacy;
        test::handover_document handover;
        const auto patch = legacy.publish(input);
        const auto hidden = handover.prepare_world(input);
        const khaoz_tiles_hash_case hash{
            {far_region.rx, far_region.rz}, raw.data(), lower.data(), static_cast<std::uint32_t>(raw.size()), 1};
        const auto read = [&](const test::product_publication& publication) {
            khaoz_tiles_digest256 digest{};
            khaoz_tiles_refusal refusal{};
            REQUIRE(khaoz_tiles_read_identity(publication.lease.token, &publication.context, KHAOZ_TILES_IDENTITY_WORLD,
                                              &hash, 1, &digest, &refusal) == KHAOZ_OK);
            REQUIRE_FALSE(refusal.present);
            return std::to_array(digest.bytes);
        };
        CHECK(read(hidden) == read(patch));
    }
}
