#include "counted_allocations.hpp"
#include "khaoz/khaoz_tiles.h"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/tiles/byte_codec.hpp"
#include "worldstore_test_document.hpp"

#include <cstddef>
#include <cstdint>
#include <new>
#include <span>
#include <string>
#include <string_view>

#include <doctest/doctest.h>

namespace {

namespace json = khaoz::worlddata::json;
namespace test = khaoz::test;

constexpr std::size_t most_allocations = 20'000;

/// Makes each allocation of the call fail in turn. The call answers true when it reported that memory ran out.
template <class Prepare, class Call> void fail_each_allocation(Prepare prepare, Call call) {
    for (std::size_t allowed = 0;; ++allowed) {
        REQUIRE(allowed < most_allocations);
        CAPTURE(allowed);
        prepare();
        test::fail_allocation_after(allowed);
        const bool reported = call();
        const bool failed = !test::allocation_failure_pending();
        test::cancel_allocation_failure();
        REQUIRE(reported == failed);
        if (!failed)
            return;
    }
}

const std::uint8_t* bytes_of(std::string_view value) {
    const void* data = value.data();
    return static_cast<const std::uint8_t*>(data);
}

std::uint32_t byte_count(std::string_view value) { return static_cast<std::uint32_t>(value.size()); }

std::string region_text() {
    std::string text = R"({"rx":0,"rz":0,"planes":[null],"objects":[],"markers":[],"unread":[)";
    for (int i = 0; i < 2'000; ++i)
        text += "1,";
    return text + "1]}";
}

struct world {
    test::OwnedWorldDocument doc;
    khaoz_tiles_publication_info info{};
    khaoz_tiles_refusal refusal{};

    std::uint64_t generation() const {
        khaoz_worldstore_lease_info held{};
        REQUIRE(khaoz_worldstore_lease_current(doc.token, &held) == KHAOZ_OK);
        REQUIRE(khaoz_worldstore_release_lease(held.lease) == KHAOZ_OK);
        return held.generation;
    }

    /// Runs the call with one allocation after another failing. Each failure leaves the published world as it was.
    template <class Prepare, class Call> void survives(Prepare prepare, Call call) {
        std::uint64_t before = 0;
        fail_each_allocation(
            [&] {
                prepare();
                before = generation();
            },
            [&] {
                const auto status = call();
                if (status == KHAOZ_OK)
                    return false;
                REQUIRE(status == KHAOZ_ERROR_OUT_OF_MEMORY);
                CHECK_FALSE(refusal.present);
                CHECK(generation() == before);
                return true;
            });
        CHECK_FALSE(refusal.present);
        CHECK(generation() > before);
    }

    khaoz_status read_manifest(std::string_view text) {
        const khaoz_tiles_manifest_desc desc{static_cast<std::uint32_t>(sizeof(desc)),
                                             KHAOZ_NATIVE_ABI_VERSION,
                                             bytes_of("world"),
                                             bytes_of(text),
                                             5,
                                             byte_count(text),
                                             KHAOZ_TILES_ORIGINAL,
                                             0};
        return khaoz_tiles_read_manifest(doc.token, &desc, &info, &refusal);
    }

    khaoz_status read_region(std::string_view text) {
        const khaoz_tiles_region_input input{static_cast<std::uint32_t>(sizeof(input)),
                                             KHAOZ_NATIVE_ABI_VERSION,
                                             bytes_of("body"),
                                             bytes_of(text),
                                             4,
                                             byte_count(text),
                                             {0, 0}};
        return khaoz_tiles_read_original_region(doc.token, &input, &info, &refusal);
    }
};

std::string manifest_text(std::string_view region) {
    using namespace khaoz::worlddata;
    const auto hash = tiles::digest_hex(sha256(std::as_bytes(std::span(region))));
    return R"({"formatVersion":1,"id":"w","planeCount":1,"regions":[{"rx":0,"rz":0,"hash":")" + hash + R"("}]})";
}

TEST_CASE("ATreeReadReportsEachFailedAllocation" * doctest::test_suite("json_allocations")) {
    std::string plain = "{\"a\":[";
    for (int i = 0; i < 4'000; ++i)
        plain += "{\"b\":1},";
    plain += "0]}";
    const std::string faulty = "{\"\\ud800\":0," + plain.substr(1);
    const auto ignore = [](const auto&, json::node) {};
    for (const auto& text : {plain, faulty}) {
        fail_each_allocation([] {},
                             [&] {
                                 const auto live = test::live_allocations();
                                 bool reported = false;
                                 bool parsed = false;
                                 // Outside a doctest macro, which would swallow the exception.
                                 try {
                                     parsed = json::reader::read(text, ignore, {.strict = true});
                                 } catch (const std::bad_alloc&) {
                                     reported = true;
                                 }
                                 const auto left = test::live_allocations();
                                 CHECK(left == live);
                                 CHECK(parsed != reported);
                                 return reported;
                             });
    }
}

TEST_CASE("AFailedManifestReadLeavesTheWorld" * doctest::test_suite("json_allocations")) {
    world store;
    const auto text = manifest_text(region_text());
    store.survives([] {}, [&] { return store.read_manifest(text); });
}

TEST_CASE("AFailedRegionReadLeavesTheWorld" * doctest::test_suite("json_allocations")) {
    world store;
    const auto region = region_text();
    REQUIRE(store.read_manifest(manifest_text(region)) == KHAOZ_OK);
    store.survives([] {}, [&] { return store.read_region(region); });
}

TEST_CASE("AFailedCanonicalReadLeavesTheWorld" * doctest::test_suite("json_allocations")) {
    world store;
    const auto region = region_text();
    REQUIRE(store.read_manifest(manifest_text(region)) == KHAOZ_OK);
    REQUIRE(store.read_region(region) == KHAOZ_OK);
    test::RetainedLease lease;
    khaoz_worldstore_lease_info held{};
    REQUIRE(khaoz_worldstore_lease_current(store.doc.token, &held) == KHAOZ_OK);
    lease.token = held.lease;
    khaoz_tiles_region_counts counts{};
    khaoz_tiles_region_buffers buffers{};
    REQUIRE(khaoz_tiles_read_region(lease.token, {0, 0}, &buffers, &counts, &store.refusal) ==
            KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    const khaoz_tiles_canonical_desc desc{static_cast<std::uint32_t>(sizeof(desc)),
                                          KHAOZ_NATIVE_ABI_VERSION,
                                          lease.token,
                                          store.info.lineage,
                                          {0, 0},
                                          counts.revision,
                                          {static_cast<std::uint32_t>(sizeof(khaoz_tiles_byte_view)),
                                           KHAOZ_NATIVE_ABI_VERSION, bytes_of(region), byte_count(region), 0}};
    store.survives([] {}, [&] { return khaoz_tiles_set_canonical(store.doc.token, &desc, &store.refusal); });
}

TEST_CASE("AFailedCatalogAppendLeavesTheWorld" * doctest::test_suite("json_allocations")) {
    world store;
    REQUIRE(store.read_manifest(manifest_text(region_text())) == KHAOZ_OK);
    constexpr std::string_view catalog = R"({"materials":[{"id":1,"name":"soil","color":"#123456"}]})";
    const khaoz_tiles_catalog_source source{static_cast<std::uint32_t>(sizeof(source)),
                                            KHAOZ_NATIVE_ABI_VERSION,
                                            bytes_of("soil"),
                                            bytes_of(catalog),
                                            4,
                                            byte_count(catalog),
                                            1,
                                            0};
    // A failed append gives up the request, so each attempt begins its own.
    store.survives(
        [&] { REQUIRE(khaoz_tiles_begin_catalog(store.doc.token, 2, &store.info, &store.refusal) == KHAOZ_OK); },
        [&] { return khaoz_tiles_load_catalog_source(store.doc.token, 0, &source, &store.info, &store.refusal); });
}

} // namespace
