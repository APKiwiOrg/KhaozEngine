#include "tiles_file_fixture.hpp"
#include "tiles_file_permissions.hpp"

#include "worlddata/common/sha256.hpp"
#include "worlddata/tiles/file_limits.hpp"
#include "worlddata/tiles/manifest_rows.hpp"

#include <algorithm>
#include <filesystem>
#include <ostream>

namespace {

using namespace khaoz::test;
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

TEST_CASE("A migrated world keeps the original capture and revision after the file is replaced" *
          doctest::test_suite("tiles_world_file")) {
    file_fixture fixture;
    file_token_owner capture, world;
    constexpr std::string_view original = R"({"formatVersion":0,"id":"before"})";
    constexpr std::string_view migrated = R"({"formatVersion":1,"id":"migrated","planeCount":2})";
    fixture.write_manifest(original);
    fixture.capture(capture);
    fixture.write_manifest(R"({"formatVersion":1,"id":"other","planeCount":3})");
    const void* text = migrated.data();
    const khaoz_tiles_byte_view input{static_cast<uint32_t>(sizeof(input)), khaoz_native_abi_version(),
                                      static_cast<const uint8_t*>(text), static_cast<uint32_t>(migrated.size()), 0};
    khaoz_tiles_file_world_info info{};
    REQUIRE(khaoz_tiles_open_world(capture.token, &input, &world.token, &info, &fixture.refusal) == KHAOZ_OK);
    REQUIRE(fixture.refusal.present == 0);
    REQUIRE(khaoz_tiles_release_file(capture.token) == KHAOZ_OK);
    capture.token = 0;
    CHECK(file_data(world.token, KHAOZ_TILES_FILE_MANIFEST_BYTES) == original);
    CHECK(info.plane_count == 2);
    CHECK(info.revision.state == KHAOZ_TILES_REVISION_PRESENT);
    CHECK(std::ranges::equal(sha256(std::as_bytes(std::span(original))),
                             std::as_bytes(std::span(info.revision.digest.bytes))));
    manifest loaded;
    REQUIRE(decode_manifest_rows(file_data(world.token, KHAOZ_TILES_FILE_MANIFEST_ROWS), loaded));
    CHECK(file_text(loaded.id) == "migrated");
}

TEST_CASE("Manifest text admission recognises BOMs and replaces ill-formed units" *
          doctest::test_suite("tiles_world_file")) {
    file_fixture fixture;
    file_token_owner capture, world;
    std::string text;
    SUBCASE("UTF-8 without a BOM and with a partial scalar") {
        text = R"({"formatVersion":1,"id":")"
               "\xe2\x82"
               R"("})";
    }
    SUBCASE("UTF-16BE with a lone surrogate") {
        text = "\xfe\xff";
        const std::u16string units = u"{\"formatVersion\":1,\"id\":\"" + std::u16string(1, char16_t{0xD800U}) + u"\"}";
        for (char16_t unit : units) {
            text.push_back(static_cast<char>(unit >> 8U));
            text.push_back(static_cast<char>(unit & 0xffU));
        }
    }
    SUBCASE("UTF-32LE with an out-of-range scalar") {
        text.assign("\xff\xfe\0\0", 4);
        constexpr std::u32string_view scalars = U"{\"formatVersion\":1,\"id\":\"x\"}";
        for (auto scalar : scalars) {
            if (scalar == U'x')
                scalar = 0x110000U;
            for (unsigned shift = 0; shift < 32; shift += 8)
                text.push_back(static_cast<char>((scalar >> shift) & 0xffU));
        }
    }
    fixture.write_manifest(text);
    fixture.capture(capture);
    khaoz_tiles_file_world_info info{};
    REQUIRE(khaoz_tiles_open_world(capture.token, nullptr, &world.token, &info, &fixture.refusal) == KHAOZ_OK);
    REQUIRE(fixture.refusal.present == 0);
    manifest loaded;
    REQUIRE(decode_manifest_rows(file_data(world.token, KHAOZ_TILES_FILE_MANIFEST_ROWS), loaded));
    CHECK(file_text(loaded.id) == "\xef\xbf\xbd");
    CHECK(file_data(world.token, KHAOZ_TILES_FILE_MANIFEST_BYTES) == text);
}

TEST_CASE("The manifest file API reports the first original refusal" * doctest::test_suite("tiles_world_file")) {
    file_fixture fixture;
    file_token_owner capture, world;
    std::string_view json;
    std::optional<std::string_view> json_path;
    khaoz_tiles_refusal_reason expected{};
    SUBCASE("Whole JSON syntax before version") {
        json = R"({"formatVersion":2,"id":})";
        expected = KHAOZ_TILES_REASON_MANIFEST_JSON_MALFORMED;
    }
    SUBCASE("Future version before DTO conversion") {
        json = R"({"formatVersion":2,"planeCount":false})";
        expected = KHAOZ_TILES_REASON_MANIFEST_FORMAT_VERSION_UNSUPPORTED;
    }
    SUBCASE("Unregistered migration before DTO conversion") {
        json = R"({"formatVersion":0,"planeCount":false})";
        expected = KHAOZ_TILES_REASON_MANIFEST_MIGRATION_MISSING;
    }
    SUBCASE("DTO conversion before header semantics") {
        json = R"({"formatVersion":1,"planeCount":0,"regions":[{"Rx":false}]})";
        expected = KHAOZ_TILES_REASON_MANIFEST_JSON_MALFORMED;
        json_path = "$.regions[0].Rx";
    }
    SUBCASE("Header before repeated coordinates") {
        json = R"({"formatVersion":1,"planeCount":0,"regions":[{},{}]})";
        expected = KHAOZ_TILES_REASON_MANIFEST_PLANE_COUNT_INVALID;
    }
    SUBCASE("Repeated coordinates before a null marker key") {
        json = R"({"formatVersion":1,"id":"valid","regions":[{},{}],"markers":[{"name":null}]})";
        expected = KHAOZ_TILES_REASON_MANIFEST_REGION_DUPLICATE;
    }
    fixture.write_manifest(json);
    fixture.capture(capture);
    khaoz_tiles_file_world_info info{};
    REQUIRE(khaoz_tiles_open_world(capture.token, nullptr, &world.token, &info, &fixture.refusal) == KHAOZ_OK);
    CHECK(world.token == 0);
    CHECK(info.revision.state == KHAOZ_TILES_REVISION_ABSENT);
    REQUIRE(fixture.refusal.present == 1);
    CHECK(fixture.refusal.reason == static_cast<uint32_t>(expected));
    CHECK(file_refusal_text(fixture.refusal, KHAOZ_TILES_FIELD_SOURCE) ==
          (fixture.folder.path / "world.json").string());
    if (expected == KHAOZ_TILES_REASON_MANIFEST_MIGRATION_MISSING) {
        CHECK(file_refusal_number<int32_t>(fixture.refusal, KHAOZ_TILES_FIELD_FORMAT_VERSION) == 0);
        CHECK(file_refusal_number<int32_t>(fixture.refusal, KHAOZ_TILES_FIELD_MIGRATION_FROM) == 0);
        CHECK(file_refusal_number<int32_t>(fixture.refusal, KHAOZ_TILES_FIELD_MIGRATION_TO) == 1);
    }
    if (expected == KHAOZ_TILES_REASON_MANIFEST_FORMAT_VERSION_UNSUPPORTED) {
        CHECK(file_refusal_number<int32_t>(fixture.refusal, KHAOZ_TILES_FIELD_FORMAT_VERSION) == 2);
        CHECK(file_refusal_number<int32_t>(fixture.refusal, KHAOZ_TILES_FIELD_SUPPORTED_FORMAT_VERSION) == 1);
    }
    if (expected == KHAOZ_TILES_REASON_MANIFEST_JSON_MALFORMED) {
        CHECK(file_refusal_cause(fixture.refusal) == static_cast<uint8_t>(manifest_cause::json));
        if (json_path) {
            CHECK(file_refusal_text(fixture.refusal, KHAOZ_TILES_FIELD_FIELD) == *json_path);
        } else {
            const auto detail = file_refusal_detail(fixture.refusal);
            CHECK_FALSE(find_file_refusal_field(detail, KHAOZ_TILES_FIELD_FIELD));
        }
    }
}

TEST_CASE("The exact manifest extent can be captured before migration" * doctest::test_suite("tiles_world_file")) {
    file_fixture fixture;
    file_token_owner capture;
    bool exceeds = false;
    SUBCASE("Exact extent") {}
    SUBCASE("One byte beyond the extent") { exceeds = true; }
    fixture.write_manifest("{}");
    std::filesystem::resize_file(fixture.folder.path / "world.json", file_limits::manifest_bytes + (exceeds ? 1U : 0U));
    REQUIRE(khaoz_tiles_capture_world(&fixture.path, &capture.token, &fixture.refusal) == KHAOZ_OK);
    if (exceeds) {
        CHECK(capture.token == 0);
        check_file_bound(fixture.refusal, "bytes", file_limits::manifest_bytes);
    } else {
        REQUIRE(capture.token != 0);
        REQUIRE(fixture.refusal.present == 0);
        uint32_t required = 0;
        CHECK(khaoz_tiles_file_data(capture.token, KHAOZ_TILES_FILE_MANIFEST_BYTES, nullptr, 0, &required) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(required == file_limits::manifest_bytes);
    }
}

TEST_CASE("Manifest values in original and migrated text count toward the same inclusive limit" *
          doctest::test_suite("tiles_world_file")) {
    file_fixture fixture;
    file_token_owner capture, world;
    bool migrated = false;
    bool exceeds = false;
    SUBCASE("Capture at the limit") {}
    SUBCASE("Capture above the limit") { exceeds = true; }
    SUBCASE("Migration at the limit") { migrated = true; }
    SUBCASE("Migration above the limit") {
        migrated = true;
        exceeds = true;
    }
    // The root, three names, two scalars and the array use seven tokens.
    const auto dense = json_number_array(R"({"formatVersion":1,"id":"valid","ignored":[)",
                                         file_limits::json_tokens - 7 + (exceeds ? 1U : 0U));
    fixture.write_manifest(migrated ? std::string_view(R"({"formatVersion":0,"id":"old"})") : dense);
    REQUIRE(khaoz_tiles_capture_world(&fixture.path, &capture.token, &fixture.refusal) == KHAOZ_OK);
    if (!migrated && exceeds) {
        CHECK(capture.token == 0);
    } else {
        REQUIRE(capture.token != 0);
        REQUIRE(fixture.refusal.present == 0);
        const void* text = dense.data();
        const khaoz_tiles_byte_view input{sizeof(khaoz_tiles_byte_view), khaoz_native_abi_version(),
                                          static_cast<const uint8_t*>(text), static_cast<uint32_t>(dense.size()), 0};
        khaoz_tiles_file_world_info info{};
        REQUIRE(khaoz_tiles_open_world(capture.token, migrated ? &input : nullptr, &world.token, &info,
                                       &fixture.refusal) == KHAOZ_OK);
        CHECK((world.token != 0) == !exceeds);
    }
    if (exceeds)
        check_file_bound(fixture.refusal, "jsonTokens", file_limits::json_tokens);
    else
        CHECK(fixture.refusal.present == 0);
}

TEST_CASE("The world plane limit applies to original and migrated manifests" *
          doctest::test_suite("tiles_world_file")) {
    file_fixture fixture;
    file_token_owner capture, world;
    bool migrated = false;
    bool exceeds = false;
    SUBCASE("Original at the limit") {}
    SUBCASE("Original above the limit") { exceeds = true; }
    SUBCASE("Migration at the limit") { migrated = true; }
    SUBCASE("Migration above the limit") {
        migrated = true;
        exceeds = true;
    }
    const auto planes = file_limits::planes + (exceeds ? 1U : 0U);
    const auto json = R"({"formatVersion":1,"id":"valid","planeCount":)" + std::to_string(planes) + "}";
    fixture.write_manifest(migrated ? std::string_view(R"({"formatVersion":0,"id":"old"})") : json);
    fixture.capture(capture);
    const void* text = json.data();
    const khaoz_tiles_byte_view input{sizeof(khaoz_tiles_byte_view), khaoz_native_abi_version(),
                                      static_cast<const uint8_t*>(text), static_cast<uint32_t>(json.size()), 0};
    khaoz_tiles_file_world_info info{};
    REQUIRE(khaoz_tiles_open_world(capture.token, migrated ? &input : nullptr, &world.token, &info, &fixture.refusal) ==
            KHAOZ_OK);
    if (exceeds) {
        CHECK(world.token == 0);
        check_file_bound(fixture.refusal, "planeCount", file_limits::planes);
    } else {
        CHECK(world.token != 0);
        CHECK(fixture.refusal.present == 0);
        CHECK(info.plane_count == static_cast<int32_t>(planes));
    }
}

TEST_CASE("The migrated byte limit precedes JSON decoding only above the limit" *
          doctest::test_suite("tiles_world_file")) {
    file_fixture fixture;
    file_token_owner capture, world;
    fixture.write_manifest(R"({"formatVersion":0,"id":"old"})");
    fixture.capture(capture);
    const std::string invalid(file_limits::manifest_bytes + 1, '!');
    const void* text = invalid.data();
    khaoz_tiles_byte_view input{sizeof(khaoz_tiles_byte_view), khaoz_native_abi_version(),
                                static_cast<const uint8_t*>(text), static_cast<uint32_t>(invalid.size() - 1), 0};
    khaoz_tiles_file_world_info info{};
    REQUIRE(khaoz_tiles_open_world(capture.token, &input, &world.token, &info, &fixture.refusal) == KHAOZ_OK);
    REQUIRE(fixture.refusal.present == 1);
    CHECK(world.token == 0);
    CHECK(fixture.refusal.reason == static_cast<uint32_t>(KHAOZ_TILES_REASON_MANIFEST_JSON_MALFORMED));
    REQUIRE(khaoz_tiles_release_refusal(fixture.refusal.detail) == KHAOZ_OK);
    fixture.refusal = {};
    ++input.count;
    REQUIRE(khaoz_tiles_open_world(capture.token, &input, &world.token, &info, &fixture.refusal) == KHAOZ_OK);
    CHECK(world.token == 0);
    check_file_bound(fixture.refusal, "bytes", file_limits::manifest_bytes);
}

TEST_CASE("Manifest capture distinguishes a missing file, a missing directory and an unreadable target" *
          doctest::test_suite("tiles_world_file")) {
    file_fixture fixture;
    file_token_owner capture;
    auto cause = KHAOZ_TILES_INNER_FILE_NOT_FOUND;
    SUBCASE("Missing manifest under an existing folder") { cause = KHAOZ_TILES_INNER_FILE_NOT_FOUND; }
    SUBCASE("Missing folder") {
        REQUIRE(std::filesystem::remove(fixture.folder.path));
        cause = KHAOZ_TILES_INNER_DIRECTORY_NOT_FOUND;
    }
    SUBCASE("Directory at the manifest path") {
        REQUIRE(std::filesystem::create_directory(fixture.folder.path / "world.json"));
        cause = KHAOZ_TILES_INNER_ACCESS_DENIED;
    }
    REQUIRE(khaoz_tiles_capture_world(&fixture.path, &capture.token, &fixture.refusal) == KHAOZ_OK);
    REQUIRE(fixture.refusal.present == 1);
    CHECK(capture.token == 0);
    CHECK(fixture.refusal.reason == static_cast<uint32_t>(KHAOZ_TILES_REASON_MANIFEST_READ_FAILED));
    const auto inner = file_refusal_field(fixture.refusal, KHAOZ_TILES_FIELD_INNER_CAUSE);
    REQUIRE(inner.size() == 13);
    CHECK(inner[8] == static_cast<uint8_t>(cause));
    CHECK(file_refusal_text(fixture.refusal, KHAOZ_TILES_FIELD_SOURCE) ==
          (fixture.folder.path / "world.json").string());
}

TEST_CASE("A regular manifest with denied file reads reports access denied" * doctest::test_suite("tiles_world_file")) {
    file_fixture fixture;
    file_token_owner capture;
    fixture.write_manifest(R"({"formatVersion":1,"id":"valid"})");
    const auto path = fixture.folder.path / "world.json";
    REQUIRE(std::filesystem::is_regular_file(path));
    const restore_file_access restore{path};
    REQUIRE(deny_fixture_read(path));
    const auto probe = as_reader([&] {
        if (std::ifstream(path, std::ios::binary))
            return 1;
        if (khaoz_tiles_capture_world(&fixture.path, &capture.token, &fixture.refusal) != KHAOZ_OK ||
            capture.token != 0 || fixture.refusal.present != 1 ||
            fixture.refusal.reason != static_cast<uint32_t>(KHAOZ_TILES_REASON_MANIFEST_READ_FAILED))
            return 2;
        return file_refusal_cause(fixture.refusal) == static_cast<uint8_t>(KHAOZ_TILES_INNER_ACCESS_DENIED) ? 0 : 3;
    });
    CHECK(probe == 0);
}

} // namespace
