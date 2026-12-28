#include "tiles_file_fixture.hpp"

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
    const khaoz_tiles_byte_view input{static_cast<uint32_t>(sizeof(input)), KHAOZ_NATIVE_ABI_VERSION,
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
        CHECK(file_refusal_field(fixture.refusal, KHAOZ_TILES_FIELD_MIGRATION_FROM) == std::vector<uint8_t>(4));
        CHECK(file_refusal_field(fixture.refusal, KHAOZ_TILES_FIELD_MIGRATION_TO) == std::vector<uint8_t>{1, 0, 0, 0});
    }
}

TEST_CASE("File capacity refuses the bound before handing a snapshot to a migration" *
          doctest::test_suite("tiles_world_file")) {
    file_fixture fixture;
    file_token_owner capture;
    std::string_view bound;
    SUBCASE("Raw extent") {
        fixture.write_manifest("{}");
        std::filesystem::resize_file(fixture.folder.path / "world.json", file_limits::manifest_bytes + 1);
        bound = "bytes";
    }
    SUBCASE("Values in ignored data") {
        std::string dense = R"({"formatVersion":1,"id":"valid","ignored":[)";
        for (std::uint64_t index = 0; index < file_limits::json_tokens; ++index)
            dense += "0,";
        dense += "0]}";
        fixture.write_manifest(dense);
        bound = "jsonTokens";
    }
    REQUIRE(khaoz_tiles_capture_world(&fixture.path, &capture.token, &fixture.refusal) == KHAOZ_OK);
    CHECK(capture.token == 0);
    REQUIRE(fixture.refusal.present == 1);
    CHECK(fixture.refusal.reason == static_cast<uint32_t>(KHAOZ_TILES_REASON_WORLD_FILE_LIMIT_EXCEEDED));
    CHECK(file_refusal_text(fixture.refusal, KHAOZ_TILES_FIELD_FIELD) == bound);
    CHECK(file_refusal_field(fixture.refusal, KHAOZ_TILES_FIELD_LIMIT).size() == sizeof(int64_t));
    CHECK(file_refusal_field(fixture.refusal, KHAOZ_TILES_FIELD_ACTUAL).size() == sizeof(int64_t));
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

} // namespace
