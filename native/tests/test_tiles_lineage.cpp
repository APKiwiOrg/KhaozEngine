#include "abi/worldstore_document.hpp"
#include "abi/worldstore_tokens.hpp"
#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "khaoz/khaoz_tiles.h"
#include "worlddata/tiles/byte_codec.hpp"
#include "worldstore_test_document.hpp"

#include <algorithm>
#include <barrier>
#include <cfenv>
#include <new>
#include <ostream>
#include <string>
#include <string_view>
#include <thread>

namespace {
using namespace khaoz::test;
using namespace khaoz::worlddata;

const uint8_t* bytes(const void* data) { return static_cast<const uint8_t*>(data); }

uint64_t generation(khaoz_worldstore_token writer) {
    RetainedLease lease;
    khaoz_worldstore_lease_info head{};
    REQUIRE(khaoz_worldstore_lease_current(writer, &head) == KHAOZ_OK);
    lease.token = head.lease;
    return head.generation;
}

TEST_CASE("ReaderLineageCannotWrite" * doctest::test_suite("tiles_lineage")) {
    OwnedWorldDocument donor, target;
    constexpr std::string_view body = R"({"rx":0,"rz":0,"planes":[null],"objects":[],"markers":[]})";
    const auto hash = tiles::digest_hex(sha256(std::as_bytes(std::span(body))));
    const auto json =
        R"({"formatVersion":1,"id":"w","planeCount":1,"regions":[{"rx":0,"rz":0,"hash":")" + hash + R"("}]})";
    const khaoz_tiles_manifest_desc manifest{static_cast<uint32_t>(sizeof(manifest)),
                                             KHAOZ_NATIVE_ABI_VERSION,
                                             bytes("world"),
                                             bytes(json.data()),
                                             5,
                                             static_cast<uint32_t>(json.size()),
                                             KHAOZ_TILES_ORIGINAL,
                                             0};
    const khaoz_tiles_region_input region{static_cast<uint32_t>(sizeof(region)),
                                          KHAOZ_NATIVE_ABI_VERSION,
                                          bytes("body"),
                                          bytes(body.data()),
                                          4,
                                          static_cast<uint32_t>(body.size()),
                                          {0, 0}};
    const khaoz_tiles_catalog_source source{
        static_cast<uint32_t>(sizeof(source)), KHAOZ_NATIVE_ABI_VERSION, bytes("source"), bytes("{}"), 6, 2, 1, 0};
    khaoz_tiles_publication_info info{};
    khaoz_tiles_refusal error{};
    const auto start = [&](auto writer) { return khaoz_tiles_read_manifest(writer, &manifest, &info, &error); };
    const auto begin = [&](auto writer) { return khaoz_tiles_begin_catalog(writer, 1, &info, &error); };
    const auto append = [&](auto writer) { return khaoz_tiles_load_catalog_source(writer, 0, &source, &info, &error); };
    const auto finish = [&](auto writer) { return khaoz_tiles_finish_catalog(writer, &info, &error); };
    const auto accept = [&](khaoz_status status) {
        REQUIRE(status == KHAOZ_OK);
        REQUIRE_FALSE(error.present);
    };
    accept(start(donor.token));
    RetainedLease read;
    khaoz_worldstore_lease_info held{};
    REQUIRE(khaoz_worldstore_lease_current(donor.token, &held) == KHAOZ_OK);
    read.token = held.lease;
    khaoz_tiles_manifest_buffers buffers{};
    khaoz_tiles_manifest_counts counts{};
    REQUIRE(khaoz_tiles_copy_manifest(read.token, &buffers, &counts, &error) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    REQUIRE(counts.lineage == info.lineage);
    REQUIRE(counts.lineage != 0);
    accept(begin(donor.token));
    const auto before = info.generation;
    const auto probe = [&](auto call) {
        const auto base = generation(target.token);
        {
            const RestoreFpEnvironment restore;
            set_upward_with_flush();
            const auto hostile = observe_fp();
            const int flags = seed_fp_exceptions();
            const auto status = call(counts.lineage);
            CHECK(std::fetestexcept(FE_ALL_EXCEPT) == flags);
            const auto after = observe_fp();
            CHECK(after.rounding == hostile.rounding);
            CHECK(after.midpoint == hostile.midpoint);
            CHECK(after.subnormal_input == hostile.subnormal_input);
            CHECK(after.subnormal_output == hostile.subnormal_output);
            REQUIRE(status == KHAOZ_ERROR_WRONG_KIND);
        }
        REQUIRE(generation(donor.token) == before);
        REQUIRE(generation(target.token) == base);
        accept(append(donor.token));
        accept(finish(donor.token));
        accept(call(target.token));
    };

    SUBCASE("read_manifest") { probe(start); }
    SUBCASE("lease_current") {
        RetainedLease acquired;
        probe([&](auto writer) {
            khaoz_worldstore_lease_info current{};
            const auto status = khaoz_worldstore_lease_current(writer, &current);
            acquired.token = current.lease;
            return status;
        });
        CHECK(acquired.token != 0);
    }
    SUBCASE("patch_collision_map") {
        khaoz_tiles_map_patch patch{};
        patch.byte_size = static_cast<uint32_t>(sizeof(patch));
        patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        patch.plane_count = 1;
        probe([&](auto writer) { return khaoz_tiles_patch_collision_map(writer, &patch, &info, &error); });
    }
    SUBCASE("destroy_document") {
        probe(khaoz_worldstore_destroy_document);
        target.token = 0;
    }
    SUBCASE("published target") {
        accept(start(target.token));
        const auto load = [&](auto writer) { return khaoz_tiles_read_original_region(writer, &region, &info, &error); };
        SUBCASE("read_original_region") { probe(load); }
        SUBCASE("begin_catalog") { probe(begin); }
        SUBCASE("load_catalog_source") {
            accept(begin(target.token));
            probe(append);
            accept(finish(target.token));
        }
        SUBCASE("finish_catalog") {
            accept(begin(target.token));
            accept(append(target.token));
            probe(finish);
        }
        SUBCASE("apply_patch") {
            khaoz_tiles_patch_desc patch{};
            patch.byte_size = static_cast<uint32_t>(sizeof(patch));
            patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
            patch.tag = static_cast<uint8_t>(KHAOZ_TILES_TRUSTED_LIVE);
            patch.lineage = info.lineage;
            patch.expected_base = info.generation;
            probe([&](auto writer) { return khaoz_tiles_apply_patch(writer, &patch, &info, &error); });
        }
        SUBCASE("set_canonical") {
            accept(load(target.token));
            RetainedLease producer;
            REQUIRE(khaoz_worldstore_lease_current(target.token, &held) == KHAOZ_OK);
            producer.token = held.lease;
            khaoz_tiles_region_counts loaded{};
            khaoz_tiles_region_buffers output{};
            REQUIRE(khaoz_tiles_read_region(producer.token, {}, &output, &loaded, &error) ==
                    KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            const khaoz_tiles_canonical_desc desc{static_cast<uint32_t>(sizeof(desc)),
                                                  KHAOZ_NATIVE_ABI_VERSION,
                                                  producer.token,
                                                  loaded.lineage,
                                                  {},
                                                  loaded.revision,
                                                  {static_cast<uint32_t>(sizeof(khaoz_tiles_byte_view)),
                                                   KHAOZ_NATIVE_ABI_VERSION, bytes(body.data()),
                                                   static_cast<uint32_t>(body.size()), 0}};
            probe([&](auto writer) { return khaoz_tiles_set_canonical(writer, &desc, &error); });
        }
    }
}

TEST_CASE("PatchUsesOnlyThePreviousPublicationLineage" * doctest::test_suite("tiles_lineage")) {
    OwnedWorldDocument owner, other;
    khaoz_tiles_patch_desc patch{};
    patch.byte_size = static_cast<uint32_t>(sizeof(patch));
    patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    patch.tag = static_cast<uint8_t>(KHAOZ_TILES_TRUSTED_LIVE);
    khaoz_tiles_publication_info info{};
    khaoz_tiles_refusal refusal{};
    const auto apply = [&](auto writer) {
        REQUIRE(khaoz_tiles_apply_patch(writer, &patch, &info, &refusal) == KHAOZ_OK);
    };
    apply(other.token);
    REQUIRE_FALSE(refusal.present);
    const auto foreign = info;
    const auto deny = [&](khaoz_tiles_admission_reason reason) {
        const auto before = generation(owner.token);
        apply(owner.token);
        REQUIRE(refusal.present == 1);
        CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
        CHECK(refusal.has_reason == 1);
        CHECK(refusal.reason == reason);
        CHECK(info.lineage == 0);
        CHECK(generation(owner.token) == before);
    };
    patch.lineage = foreign.lineage;
    deny(KHAOZ_TILES_WRONG_LINEAGE);
    patch.lineage = 0;
    apply(owner.token);
    REQUIRE_FALSE(refusal.present);
    const auto first = info;
    REQUIRE(first.generation != 0);
    REQUIRE(first.generation == foreign.generation);
    REQUIRE(first.lineage != 0);
    REQUIRE(first.lineage != foreign.lineage);
    deny(KHAOZ_TILES_STALE_BASE);
    patch.expected_base = first.generation;
    deny(KHAOZ_TILES_WRONG_LINEAGE);
    patch.lineage = foreign.lineage;
    deny(KHAOZ_TILES_WRONG_LINEAGE);
    patch.lineage = first.lineage;
    apply(owner.token);
    REQUIRE_FALSE(refusal.present);
    CHECK(info.lineage == first.lineage);
    CHECK(info.generation == first.generation);
}

TEST_CASE("DocumentLineagesBurnFailedReservationsAndStopAtTheLastUntaggedId" * doctest::test_suite("tiles_lineage")) {
    constexpr uint64_t last = (uint64_t{1} << 36u) - 1;
    document_lineages sequence(last - 2);
    auto fail = [](auto&, uint64_t, const auto&) { throw std::bad_alloc{}; };
    token_table<registered_document, token_kind::document, decltype(fail)> failing(1, fail);
    khaoz_worldstore_token rejected = 17;
    CHECK_THROWS_AS(static_cast<void>(sequence.create(failing, rejected)), std::bad_alloc);
    CHECK(rejected == 0);

    token_table<registered_document, token_kind::document> documents;
    std::barrier start(2);
    khaoz_worldstore_token first{}, second{};
    khaoz_status concurrent = KHAOZ_ERROR_INTERNAL;
    std::jthread creator([&] {
        const khaoz::fp::FpScope scope;
        start.arrive_and_wait();
        concurrent = sequence.create(documents, first);
    });
    start.arrive_and_wait();
    const auto local = sequence.create(documents, second);
    creator.join();
    REQUIRE(concurrent == KHAOZ_OK);
    REQUIRE(local == KHAOZ_OK);
    std::shared_ptr<registered_document> a, b;
    REQUIRE(documents.acquire(first, a) == KHAOZ_OK);
    REQUIRE(documents.acquire(second, b) == KHAOZ_OK);
    CHECK(std::min(a->lineage, b->lineage) == last - 1);
    CHECK(std::max(a->lineage, b->lineage) == last);
    rejected = first;
    CHECK(sequence.create(documents, rejected) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(rejected == 0);
    CHECK(sequence.create(documents, rejected) == KHAOZ_ERROR_UNSUPPORTED);
    CHECK(rejected == 0);
}

TEST_CASE("DocumentOwnerChecksPreserveAliasedStorage" * doctest::test_suite("tiles_lineage")) {
    alignas(khaoz_worldstore_token)
        khaoz_worldstore_document_desc desc{static_cast<uint32_t>(sizeof(desc)), KHAOZ_NATIVE_ABI_VERSION};
    void* input = &desc;
    CHECK(khaoz_worldstore_create_document(&desc, static_cast<khaoz_worldstore_token*>(input)) ==
          KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(desc.byte_size == sizeof(desc));
    CHECK(desc.abi_version == KHAOZ_NATIVE_ABI_VERSION);
    khaoz_worldstore_change row{};
    row.generation = 23;
    void* shared = &row.generation;
    CHECK(khaoz_worldstore_read_changes(0, 0, &row, 1, static_cast<khaoz_worldstore_change_counts*>(shared)) ==
          KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(row.generation == 23);
}
} // namespace
