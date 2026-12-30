#include "common/fp_scope.hpp"
#include "khaoz/khaoz_tiles.h"
#include "tiles_file_fixture.hpp"
#include "worlddata/json/json_reader.hpp"
#include "worlddata/tiles/file_limits.hpp"
#include "worlddata/tiles/manifest_text.hpp"
#include "worlddata/tiles/region_read.hpp"
#include "worldstore_test_document.hpp"

#include <cstdlib>
#include <limits>
#include <new>
#include <string>
#include <string_view>
#include <utility>

namespace {
thread_local bool reject_catalog_allocations = false;
thread_local std::size_t largest_allocation = std::numeric_limits<std::size_t>::max();

struct fail_catalog_allocations {
    fail_catalog_allocations() { reject_catalog_allocations = true; }
    ~fail_catalog_allocations() { reject_catalog_allocations = false; }
};

struct allocation_limit {
    explicit allocation_limit(std::size_t bytes) { largest_allocation = bytes; }
    ~allocation_limit() { largest_allocation = std::numeric_limits<std::size_t>::max(); }
};
} // namespace

void* operator new(std::size_t size) {
    if (reject_catalog_allocations || size > largest_allocation)
        throw std::bad_alloc{};
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): This executable isolates allocation failure during append.
    if (auto* memory = std::malloc(size ? size : 1))
        return memory;
    throw std::bad_alloc{};
}

void* operator new(std::size_t size, const std::nothrow_t&) noexcept {
    try {
        return ::operator new(size);
    } catch (const std::bad_alloc&) {
        return nullptr;
    }
}

void operator delete(void* memory) noexcept {
    // NOLINTNEXTLINE(cppcoreguidelines-avoid-malloc): Match this executable's scalar allocation.
    std::free(memory);
}

void operator delete(void* memory, std::size_t) noexcept { ::operator delete(memory); }

void operator delete(void* memory, const std::nothrow_t&) noexcept { ::operator delete(memory); }

namespace {
const uint8_t* catalog_bytes(const void* text) { return static_cast<const uint8_t*>(text); }

TEST_CASE("FailedCatalogAppendCannotResumeWithoutCleanupMemory" * doctest::test_suite("tiles_catalog_failure")) {
    khaoz::test::OwnedWorldDocument owner;
    khaoz_tiles_publication_info info{};
    khaoz_tiles_refusal refusal{};
    constexpr std::string_view header = R"({"formatVersion":1,"id":"world"})";
    const khaoz_tiles_manifest_desc desc{static_cast<uint32_t>(sizeof(desc)),
                                         khaoz_native_abi_version(),
                                         catalog_bytes("world"),
                                         catalog_bytes(header.data()),
                                         5,
                                         static_cast<uint32_t>(header.size()),
                                         KHAOZ_TILES_ORIGINAL,
                                         0};
    REQUIRE(khaoz_tiles_read_manifest(owner.token, &desc, &info, &refusal) == KHAOZ_OK);
    REQUIRE_FALSE(refusal.present);
    constexpr std::string_view json = R"({"materials":[{"id":1,"name":"soil","color":"#123456"}]})";
    const khaoz_tiles_catalog_source source{static_cast<uint32_t>(sizeof(source)),
                                            khaoz_native_abi_version(),
                                            catalog_bytes("soil"),
                                            catalog_bytes(json.data()),
                                            4,
                                            static_cast<uint32_t>(json.size()),
                                            1,
                                            0};
    const auto append = [&] { return khaoz_tiles_load_catalog_source(owner.token, 0, &source, &info, &refusal); };
    const auto append_without_memory = [&] {
        const fail_catalog_allocations fail;
        return append();
    };
    const auto begin = [&](uint32_t count) {
        REQUIRE(khaoz_tiles_begin_catalog(owner.token, count, &info, &refusal) == KHAOZ_OK);
        REQUIRE_FALSE(refusal.present);
    };
    const auto rejected = [&] {
        CHECK(refusal.present == 1);
        CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
        CHECK(refusal.reason == KHAOZ_TILES_CATALOG_NOT_BUILDING);
        CHECK(info.binding == 0);
    };
    SUBCASE("extra append to an empty request") {
        begin(0);
        const auto status = append_without_memory();
        CHECK(status == KHAOZ_OK);
        CHECK(refusal.reason == KHAOZ_TILES_CATALOG_ORDINAL);
    }
    SUBCASE("allocation failure during a valid append") {
        begin(1);
        const auto status = append_without_memory();
        CHECK(status == KHAOZ_ERROR_OUT_OF_MEMORY);
        CHECK_FALSE(refusal.present);
        REQUIRE(append() == KHAOZ_OK);
        rejected();
    }
    REQUIRE(khaoz_tiles_finish_catalog(owner.token, &info, &refusal) == KHAOZ_OK);
    rejected();
    begin(1);
    REQUIRE(append() == KHAOZ_OK);
    REQUIRE_FALSE(refusal.present);
    REQUIRE(khaoz_tiles_finish_catalog(owner.token, &info, &refusal) == KHAOZ_OK);
    REQUIRE_FALSE(refusal.present);
    CHECK(info.selection == KHAOZ_TILES_COMPLETE);
    CHECK(info.binding != 0);
}

template <class Copy> bool runs_out_of_memory(Copy copy) {
    const fail_catalog_allocations failing;
    try {
        static_cast<void>(copy());
    } catch (const std::bad_alloc&) {
        return true;
    }
    return false;
}

TEST_CASE("AFailedCopyOfATextLeavesBothTexts" * doctest::test_suite("tiles_catalog_failure")) {
    using khaoz::worlddata::tiles::manifest_text;
    const manifest_text bytes(std::string(100, 'x'));
    const manifest_text units(std::u16string(100, u'x'));
    for (const auto& [from, other] : {std::pair(bytes, units), std::pair(units, bytes)}) {
        manifest_text target(other);
        CHECK(runs_out_of_memory([&] { return manifest_text(from); }));
        CHECK(runs_out_of_memory([&] { return &(target = from); }));
        CHECK(target == other);
        target = from;
        CHECK(target == from);
    }
}

TEST_CASE("The JSON tree allocator reports exhaustion distinctly from syntax" *
          doctest::test_suite("tiles_catalog_failure")) {
    using khaoz::worlddata::json::reader;
    constexpr auto visit = [](const khaoz::fp::FpScope&, khaoz::worlddata::json::node) {};
    const auto parse = [&] { return reader::read("{}", visit); };
    CHECK(runs_out_of_memory(parse));
    CHECK(parse());
}

TEST_CASE("An oversized manifest is refused without allocating its payload" *
          doctest::test_suite("tiles_catalog_failure")) {
    using khaoz::test::file_fixture;
    using khaoz::test::file_token_owner;
    using khaoz::worlddata::tiles::file_limits;
    file_fixture fixture;
    file_token_owner capture;
    fixture.write_manifest("{}");
    std::filesystem::resize_file(fixture.folder.path / "world.json", file_limits::manifest_bytes + 1);
    const auto capture_with_bound = [&] {
        const allocation_limit bounded(file_limits::mib);
        return khaoz_tiles_capture_world(&fixture.path, &capture.token, &fixture.refusal);
    };
    REQUIRE(capture_with_bound() == KHAOZ_OK);
    CHECK(capture.token == 0);
    REQUIRE(fixture.refusal.present == 1);
    CHECK(fixture.refusal.reason == static_cast<uint32_t>(KHAOZ_TILES_REASON_WORLD_FILE_LIMIT_EXCEEDED));
}

TEST_CASE("Oversized plane arrays are validated without retaining every plane" *
          doctest::test_suite("tiles_catalog_failure")) {
    using namespace khaoz::worlddata::tiles;
    constexpr int32_t plane_count = 8192;
    std::string json = R"({"planes":[)";
    for (int32_t index = 1; index < plane_count; ++index)
        json += "{},";
    bool invalid_plane = false;
    SUBCASE("Valid plane DTOs reach the count check") { json += "{}]}"; }
    SUBCASE("The final plane still receives DTO validation") {
        invalid_plane = true;
        json += R"({"heights":false}]})";
    }
    region_block region;
    refusal_detail refusal;
    const khaoz::fp::FpScope fp;
    const auto read = [&] {
        const allocation_limit bounded(std::size_t{512} * 1024);
        return decode_region_body(fp, {json, "r_0_0.json", {}, true}, 1, region, refusal);
    };
    REQUIRE(read() == KHAOZ_ERROR_INVALID_ARGUMENT);
    if (invalid_plane) {
        CHECK(refusal.reason == KHAOZ_TILES_REASON_REGION_JSON_MALFORMED);
        CHECK(refusal.field == "$.planes[8191].heights");
    } else {
        CHECK(refusal.reason == KHAOZ_TILES_REASON_REGION_PLANE_COUNT_MISMATCH);
        CHECK(refusal.actual_plane_count == plane_count);
        CHECK(refusal.expected_plane_count == 1);
    }
}
} // namespace
