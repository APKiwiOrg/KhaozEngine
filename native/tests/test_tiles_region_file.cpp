#include "tiles_file_fixture.hpp"
#include "tiles_file_permissions.hpp"

#include "worlddata/tiles/byte_codec.hpp"
#include "worlddata/tiles/file_limits.hpp"
#include "worlddata/tiles/region_file.hpp"

#include <algorithm>
#include <array>
#include <iterator>
#include <ostream>

namespace {

using namespace khaoz::test;
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

constexpr khaoz_tiles_region_coord key{0, 0};
constexpr std::string_view valid_body = R"({"rx":0,"rz":0,"planes":[null]})";

std::string hash_text(std::string_view content) { return digest_hex(sha256(std::as_bytes(std::span(content)))); }

struct region_fixture {
    file_fixture files;
    std::filesystem::path directory = files.folder.path / "regions";
    std::filesystem::path normal = directory / "r_0_0.json";
    std::vector<uint16_t> hash_units;
    khaoz_tiles_text_view expected{};
    uint32_t staged = 0;

    region_fixture() { std::filesystem::create_directory(directory); }

    void hash(std::string_view hash) {
        hash_units.assign(hash.begin(), hash.end());
        expected = {hash_units.data(), static_cast<uint32_t>(hash_units.size()), 1, {}};
    }

    void write_normal(std::string_view content) const { files::test::put_file(normal, content); }

    void write_stage(std::string_view expected_name, std::string_view content) const {
        khaoz::worlddata::files::test::put_file(directory / ("r_0_0.json." + std::string(expected_name) + ".new"),
                                                content);
    }

    khaoz_status read(file_token_owner& bytes) {
        return khaoz_tiles_read_region_file(&files.path, key, &expected, &bytes.token, &staged, &files.refusal);
    }

    khaoz_status load(file_token_owner& region, int32_t planes = 1) {
        return khaoz_tiles_load_file_region(&files.path, key, &expected, planes, &region.token, &staged,
                                            &files.refusal);
    }
};

struct shares {
    std::array<khaoz_tiles_shared_plane, 1> planes{};
    khaoz_tiles_shared_region region{};

    shares() = default;
    shares(const shares&) = delete;
    shares& operator=(const shares&) = delete;
    ~shares() {
        for (const auto& entry : planes.front().layers)
            release(entry);
        release(region.objects);
        release(region.markers);
    }

    static void release(const khaoz_tiles_shared_block& part) {
        if (part.block != 0)
            khaoz_tiles_block_release(part.block);
    }
};

std::string read_test_file(const std::filesystem::path& path) {
    std::ifstream stream(path, std::ios::binary);
    REQUIRE(stream.is_open());
    return {std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
}

struct read_only_fixture {
    std::array<std::filesystem::path, 4> paths;
    ~read_only_fixture() {
        for (const auto& path : paths)
            static_cast<void>(set_write_access(path, true));
    }
};

TEST_CASE("The lowercase hash stage can recover every kind of failed normal read" *
          doctest::test_suite("tiles_region_file")) {
    region_fixture fixture;
    file_token_owner bytes;
    const auto lower = hash_text(valid_body);
    std::string upper(lower);
    std::ranges::transform(upper, upper.begin(),
                           [](char digit) { return digit >= 'a' ? static_cast<char>(digit - 'a' + 'A') : digit; });
    fixture.hash(upper);
    fixture.write_stage(lower, valid_body);
    SUBCASE("No normal file") {}
    SUBCASE("Normal hash mismatch") { fixture.write_normal("not the selected revision"); }
    SUBCASE("Normal extent exceeds the cap") {
        fixture.write_normal("");
        std::filesystem::resize_file(fixture.normal, file_limits::region_bytes + 1);
    }
    SUBCASE("Normal name is a directory") { REQUIRE(std::filesystem::create_directory(fixture.normal)); }
    REQUIRE(fixture.read(bytes) == KHAOZ_OK);
    REQUIRE(fixture.files.refusal.present == 0);
    CHECK(fixture.staged == 1);
    CHECK(file_data(bytes.token, KHAOZ_TILES_FILE_REGION_BYTES) == valid_body);
}

TEST_CASE("Normal digest wins and invalid stage names cannot replace its refusal" *
          doctest::test_suite("tiles_region_file")) {
    region_fixture fixture;
    file_token_owner bytes;
    constexpr std::string_view normal_revision = "normal revision";
    const auto lower = hash_text(valid_body);
    auto expected = lower;
    fixture.write_normal(normal_revision);
    SUBCASE("A bad stage cannot replace the normal digest") { fixture.write_stage(lower, "stage revision"); }
    SUBCASE("A non-digest is kept as text") {
        expected = "../wrong";
        fixture.write_stage(lower, valid_body);
    }
    fixture.hash(expected);
    REQUIRE(fixture.read(bytes) == KHAOZ_OK);
    CHECK(bytes.token == 0);
    CHECK(fixture.staged == 0);
    const auto& refusal = fixture.files.refusal;
    REQUIRE(refusal.present == 1);
    CHECK(refusal.reason == static_cast<uint32_t>(KHAOZ_TILES_REASON_REGION_HASH_MISMATCH));
    CHECK(refusal.scalar_presence == static_cast<uint64_t>(KHAOZ_TILES_HAS_REGION));
    CHECK(refusal.rx == key.rx);
    CHECK(refusal.rz == key.rz);
    CHECK(file_refusal_text(refusal, KHAOZ_TILES_FIELD_SOURCE) == fixture.normal.string());
    CHECK(file_refusal_text(refusal, KHAOZ_TILES_FIELD_ACTUAL_HASH) == hash_text(normal_revision));
    const auto spelling = file_refusal_field(refusal, KHAOZ_TILES_FIELD_EXPECTED_HASH);
    REQUIRE(spelling.size() == expected.size() * 2);
    for (std::size_t index = 0; index < expected.size(); ++index) {
        CHECK(spelling[2 * index] == static_cast<uint8_t>(expected[index]));
        CHECK(spelling[(2 * index) + 1] == 0);
    }
}

TEST_CASE("A failed stage keeps the normal file's I/O cause" * doctest::test_suite("tiles_region_file")) {
    region_fixture fixture;
    file_token_owner bytes;
    const auto lower = hash_text(valid_body);
    fixture.hash(lower);
    fixture.write_stage(lower, "bad stage");
    REQUIRE(fixture.read(bytes) == KHAOZ_OK);
    CHECK(bytes.token == 0);
    CHECK(fixture.staged == 0);
    const auto& refusal = fixture.files.refusal;
    REQUIRE(refusal.present == 1);
    CHECK(refusal.reason == static_cast<uint32_t>(KHAOZ_TILES_REASON_REGION_READ_FAILED));
    CHECK(refusal.scalar_presence == static_cast<uint64_t>(KHAOZ_TILES_HAS_REGION));
    CHECK(file_refusal_text(refusal, KHAOZ_TILES_FIELD_SOURCE) == fixture.normal.string());
    const auto inner = file_refusal_field(refusal, KHAOZ_TILES_FIELD_INNER_CAUSE);
    REQUIRE(inner.size() == 13);
    CHECK(inner[8] == static_cast<uint8_t>(KHAOZ_TILES_INNER_FILE_NOT_FOUND));
    CHECK(file_refusal_field(refusal, KHAOZ_TILES_FIELD_ACTUAL_HASH).empty());
}

TEST_CASE("Promotion between attempts retries the normal name and keeps the first failure if it still cannot load" *
          doctest::test_suite("tiles_region_file")) {
    struct answer {
        region_file_name name;
        khaoz_status status;
        khaoz_tiles_refusal_reason reason;
    };
    bool promoted = false;
    SUBCASE("Final normal read sees promoted bytes") { promoted = true; }
    SUBCASE("Final normal read fails differently") {}
    const std::array script{
        answer{region_file_name::normal, KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_TILES_REASON_REGION_HASH_MISMATCH},
        answer{region_file_name::staged, KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_TILES_REASON_REGION_READ_FAILED},
        answer{region_file_name::normal, promoted ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT,
               KHAOZ_TILES_REASON_WORLD_FILE_PATH_UNSAFE}};
    std::size_t next = 0;
    verified_region_file file;
    refusal_detail refusal;
    constexpr std::string_view first_source = "world/regions/r_0_0.json";
    const auto read = [&](region_file_name name, verified_region_file& found, refusal_detail& error) {
        REQUIRE(next < script.size());
        const auto& step = script[next++];
        CHECK(name == step.name);
        if (step.status == KHAOZ_OK) {
            found.bytes = {std::byte{42}};
            found.source = first_source;
        } else {
            error.reason = step.reason;
            if (step.reason == KHAOZ_TILES_REASON_REGION_HASH_MISMATCH) {
                error.source_name = first_source;
                error.actual_hash = "old digest";
            }
        }
        return step.status;
    };
    const auto status = select_region_file(true, file, refusal, read);
    if (promoted) {
        REQUIRE(status == KHAOZ_OK);
        CHECK(file.bytes == std::vector{std::byte{42}});
        CHECK(file.source == first_source);
        CHECK_FALSE(file.staged);
    } else {
        REQUIRE(status == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.reason == KHAOZ_TILES_REASON_REGION_HASH_MISMATCH);
        CHECK(refusal.source_name == first_source);
        CHECK(refusal.actual_hash == "old digest");
    }
}

TEST_CASE("A regular region with denied reads can recover from a matching stage" *
          doctest::test_suite("tiles_region_file")) {
    region_fixture fixture;
    file_token_owner bytes;
    const auto lower = hash_text(valid_body);
    fixture.hash(lower);
    fixture.write_normal(valid_body);
    bool matching = true;
    SUBCASE("Matching stage") { fixture.write_stage(lower, valid_body); }
    SUBCASE("No usable stage") {
        matching = false;
        fixture.write_stage(lower, "bad stage");
    }
    REQUIRE(std::filesystem::is_regular_file(fixture.normal));
    const restore_file_access restore{fixture.normal};
    REQUIRE(deny_fixture_read(fixture.normal));
    const auto probe = as_reader([&] {
        if (std::ifstream(fixture.normal, std::ios::binary))
            return 1;
        if (fixture.read(bytes) != KHAOZ_OK)
            return 2;
        const auto& refused = fixture.files.refusal;
        if (matching)
            return refused.present == 0 && bytes.token != 0 && fixture.staged == 1 ? 0 : 3;
        if (bytes.token != 0 || refused.present != 1 ||
            refused.reason != static_cast<uint32_t>(KHAOZ_TILES_REASON_REGION_READ_FAILED))
            return 4;
        return file_refusal_cause(refused) == static_cast<uint8_t>(KHAOZ_TILES_INNER_ACCESS_DENIED) ? 0 : 5;
    });
    CHECK(probe == 0);
}

TEST_CASE("Region admission preserves the first DTO and semantic refusal" * doctest::test_suite("tiles_region_file")) {
    region_fixture fixture;
    file_token_owner region;
    std::string_view body;
    int32_t live_planes = 1;
    khaoz_tiles_refusal_reason expected{};
    SUBCASE("Matching digest admits a syntax check before geometry") {
        body = R"({"rx":0,"rz":0,"planes":[})";
        expected = KHAOZ_TILES_REASON_REGION_JSON_MALFORMED;
    }
    SUBCASE("Coordinate before plane count") {
        body = R"({"rx":1,"rz":0,"planes":[]})";
        expected = KHAOZ_TILES_REASON_REGION_COORDINATE_MISMATCH;
    }
    SUBCASE("Plane count before object placement") {
        body = R"({"rx":0,"rz":0,"planes":[],"objects":[{"x":64}]})";
        expected = KHAOZ_TILES_REASON_REGION_PLANE_COUNT_MISMATCH;
    }
    SUBCASE("A changed live plane count is compared to the file after its coordinate") {
        body = valid_body;
        live_planes = 0;
        expected = KHAOZ_TILES_REASON_REGION_PLANE_COUNT_MISMATCH;
    }
    SUBCASE("Channels before object placement") {
        body = R"({"rx":0,"rz":0,"planes":[{"heights":"AA=="}],"objects":[{"x":64}]})";
        expected = KHAOZ_TILES_REASON_LAYER_BYTE_COUNT_MISMATCH;
    }
    SUBCASE("Object anchor before plane") {
        body = R"({"rx":0,"rz":0,"planes":[null],"objects":[{"id":19,"archetypeId":"gate","x":64,"z":0,"plane":2}]})";
        expected = KHAOZ_TILES_REASON_REGION_OBJECT_OUTSIDE_BOUNDS;
    }
    fixture.write_normal(body);
    fixture.hash(hash_text(body));
    REQUIRE(fixture.load(region, live_planes) == KHAOZ_OK);
    CHECK(region.token == 0);
    const auto& refusal = fixture.files.refusal;
    REQUIRE(refusal.present == 1);
    CHECK(refusal.reason == static_cast<uint32_t>(expected));
    CHECK(file_refusal_text(refusal, KHAOZ_TILES_FIELD_SOURCE) == fixture.normal.string());
    if (expected == KHAOZ_TILES_REASON_REGION_JSON_MALFORMED) {
        CHECK(refusal.scalar_presence == 0);
        CHECK(file_refusal_text(refusal, KHAOZ_TILES_FIELD_FIELD) == "$.planes[0]");
        CHECK(file_refusal_cause(refusal) == static_cast<uint8_t>(manifest_cause::json));
    }
    if (expected == KHAOZ_TILES_REASON_REGION_PLANE_COUNT_MISMATCH) {
        CHECK(file_refusal_number<int32_t>(refusal, KHAOZ_TILES_FIELD_ACTUAL_PLANE_COUNT) ==
              (live_planes == 0 ? 1 : 0));
        CHECK(file_refusal_number<int32_t>(refusal, KHAOZ_TILES_FIELD_EXPECTED_PLANE_COUNT) == live_planes);
    }
    if (expected == KHAOZ_TILES_REASON_REGION_OBJECT_OUTSIDE_BOUNDS) {
        CHECK((refusal.scalar_presence & KHAOZ_TILES_HAS_OBJECT_ID) != 0);
        CHECK(refusal.object_id == 19);
        CHECK(file_refusal_text(refusal, KHAOZ_TILES_FIELD_ARCHETYPE_ID) == "gate");
        const auto tile = file_refusal_number<std::array<int32_t, 3>>(refusal, KHAOZ_TILES_FIELD_TILE);
        CHECK(tile == std::array<int32_t, 3>{64, 0, 2});
    }
}

TEST_CASE("Verified region bytes admit the exact extent and refuse one byte beyond it" *
          doctest::test_suite("tiles_region_file")) {
    region_fixture fixture;
    file_token_owner bytes;
    bool exceeds = false;
    SUBCASE("Exact extent") {}
    SUBCASE("One byte beyond it") { exceeds = true; }
    fixture.write_normal("");
    std::filesystem::resize_file(fixture.normal, file_limits::region_bytes + (exceeds ? 1U : 0U));
    // SHA-256 of 64 MiB of zero bytes.
    fixture.hash("3b6a07d0d404fab4e23b6d34bc6696a6a312dd92821332385e5af7c01c421351");
    REQUIRE(fixture.read(bytes) == KHAOZ_OK);
    if (exceeds) {
        CHECK(bytes.token == 0);
        check_file_bound(fixture.files.refusal, "bytes", file_limits::region_bytes);
    } else {
        REQUIRE(bytes.token != 0);
        REQUIRE(fixture.files.refusal.present == 0);
        uint32_t required = 0;
        CHECK(khaoz_tiles_file_data(bytes.token, KHAOZ_TILES_FILE_REGION_BYTES, nullptr, 0, &required) ==
              KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(required == file_limits::region_bytes);
    }
}

TEST_CASE("A matching region digest still requires its token and plane limits" *
          doctest::test_suite("tiles_region_file")) {
    region_fixture fixture;
    file_token_owner region;
    int32_t planes = 1;
    bool exceeds = false;
    std::string body;
    std::string_view field;
    int64_t bound = 0;
    SUBCASE("JSON token count") {
        SUBCASE("At the limit") {}
        SUBCASE("Above the limit") { exceeds = true; }
        field = "jsonTokens";
        bound = file_limits::json_tokens;
        // The root, two names, two arrays and the one plane use six tokens.
        body = json_number_array(R"({"planes":[null],"ignored":[)", file_limits::json_tokens - 6 + (exceeds ? 1U : 0U));
    }
    SUBCASE("Plane count") {
        SUBCASE("At the limit") {}
        SUBCASE("Above the limit") { exceeds = true; }
        field = "planeCount";
        bound = file_limits::planes;
        planes = static_cast<int32_t>(file_limits::planes) + (exceeds ? 1 : 0);
        body = R"({"planes":[)";
        for (int32_t index = 1; index < planes; ++index)
            body += "null,";
        body += "null]}";
    }
    fixture.write_normal(body);
    fixture.hash(hash_text(body));
    REQUIRE(fixture.load(region, planes) == KHAOZ_OK);
    CHECK((region.token != 0) == !exceeds);
    if (exceeds)
        check_file_bound(fixture.files.refusal, field, bound);
    else
        CHECK(fixture.files.refusal.present == 0);
}

TEST_CASE("A matching empty body still refuses construction with zero live planes" *
          doctest::test_suite("tiles_region_file")) {
    region_fixture fixture;
    file_token_owner region;
    constexpr std::string_view empty = R"({"planes":[]})";
    fixture.write_normal(empty);
    fixture.hash(hash_text(empty));
    REQUIRE(fixture.load(region, 0) == KHAOZ_OK);
    CHECK(region.token == 0);
    const auto& refusal = fixture.files.refusal;
    REQUIRE(refusal.present == 1);
    CHECK(refusal.family == static_cast<uint8_t>(KHAOZ_TILES_FAMILY_INPUT_CONTRACT));
    CHECK(refusal.reason == static_cast<uint32_t>(KHAOZ_TILES_ARGUMENT_OUT_OF_RANGE));
    CHECK(file_refusal_text(refusal, KHAOZ_TILES_FIELD_FIELD) == "planeCount");
}

TEST_CASE("A wrong or released owner clears stale region share records without releasing their blocks" *
          doctest::test_suite("tiles_region_file")) {
    file_fixture fixture;
    fixture.write_manifest(R"({"formatVersion":1,"id":"valid"})");
    file_token_owner capture;
    fixture.capture(capture);
    auto token = capture.token;
    khaoz_status expected = KHAOZ_ERROR_WRONG_KIND;
    SUBCASE("Wrong token kind") {}
    SUBCASE("Released token") {
        REQUIRE(khaoz_tiles_release_file(capture.token) == KHAOZ_OK);
        capture.token = 0;
        expected = KHAOZ_ERROR_STALE_HANDLE;
    }
    shares original;
    auto& layer = original.planes.front().layers[0];
    void* address = nullptr;
    REQUIRE(khaoz_tiles_block_create(KHAOZ_TILES_BLOCK_BYTES, 1, nullptr, nullptr, 0, &layer.block, &address) ==
            KHAOZ_OK);
    layer.address = address;
    std::array slots{original.planes.front(), original.planes.front()};
    khaoz_tiles_shared_region shared{1, 0, layer, layer};
    khaoz_tiles_layer_counts before{}, after{};
    REQUIRE(khaoz_tiles_block_usage(&before) == KHAOZ_OK);
    CHECK(khaoz_tiles_share_region(token, slots.data(), static_cast<uint32_t>(slots.size()), &shared,
                                   &fixture.refusal) == expected);
    CHECK(shared.plane_count == 0);
    CHECK(shared.objects.block == 0);
    CHECK(shared.markers.block == 0);
    for (const auto& plane : slots) {
        CHECK(plane.layers[0].block == 0);
        CHECK(plane.layers[0].address == nullptr);
    }
    REQUIRE(khaoz_tiles_block_usage(&after) == KHAOZ_OK);
    CHECK(after.holders == before.holders);
}

TEST_CASE("Layer and row shares survive release of the detached region and each other" *
          doctest::test_suite("tiles_region_file")) {
    region_fixture fixture;
    file_token_owner region;
    std::string channel(10924, 'A');
    channel.replace(0, 4, "KgAA");
    channel.back() = '=';
    const auto body = R"({"planes":[{"underlay":")" + channel +
                      R"("}],"objects":[{"id":19,"archetypeId":"gate","tags":["open"]}],"markers":[{"name":"door"}]})";
    fixture.write_normal(body);
    fixture.hash(hash_text(body));
    REQUIRE(fixture.load(region) == KHAOZ_OK);
    REQUIRE(fixture.files.refusal.present == 0);
    CHECK(fixture.staged == 0);

    shares first, second;
    REQUIRE(khaoz_tiles_share_region(region.token, nullptr, 0, &first.region, &fixture.files.refusal) ==
            KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    CHECK(first.region.plane_count == 1);
    CHECK(first.region.objects.block == 0);
    REQUIRE(khaoz_tiles_share_region(region.token, first.planes.data(), 1, &first.region, &fixture.files.refusal) ==
            KHAOZ_OK);
    REQUIRE(khaoz_tiles_share_region(region.token, second.planes.data(), 1, &second.region, &fixture.files.refusal) ==
            KHAOZ_OK);
    khaoz_tiles_layer_counts retained{};
    REQUIRE(khaoz_tiles_block_usage(&retained) == KHAOZ_OK);
    REQUIRE(khaoz_tiles_release_file(region.token) == KHAOZ_OK);
    region.token = 0;
    khaoz_tiles_layer_counts after{};
    REQUIRE(khaoz_tiles_block_usage(&after) == KHAOZ_OK);
    REQUIRE(after.bytes == retained.bytes);

    auto& underlay = first.planes.front().layers[1];
    const auto& other_underlay = second.planes.front().layers[1];
    CHECK(underlay.address == other_underlay.address);
    REQUIRE(underlay.block != other_underlay.block);
    REQUIRE(khaoz_tiles_block_release(underlay.block) == KHAOZ_OK);
    underlay.block = 0;
    REQUIRE(other_underlay.address != nullptr);
    CHECK(other_underlay.slots == 4096);
    CHECK(*static_cast<const uint16_t*>(other_underlay.address) == 42);
    REQUIRE(first.region.objects.slots == 1);
    REQUIRE(first.region.markers.slots == 1);
    REQUIRE(first.region.objects.address != nullptr);
    REQUIRE(first.region.markers.address != nullptr);
    const auto* object = static_cast<const khaoz_tiles_object_slot*>(first.region.objects.address);
    const auto* marker = static_cast<const khaoz_tiles_marker_slot*>(first.region.markers.address);
    CHECK(object->id == 19);
    CHECK(object->archetype.length == 4);
    CHECK(object->tags.length > 0);
    CHECK(marker->name.length == 4);
}

TEST_CASE("A denied-write folder can open, stream from staging and reload without changing the tree" *
          doctest::test_suite("tiles_region_file")) {
    region_fixture fixture;
    const auto digest = hash_text(valid_body);
    const auto content = R"({"formatVersion":1,"id":"read","planeCount":1,"regions":[{"hash":")" + digest + R"("}]})";
    fixture.files.write_manifest(content);
    fixture.hash(digest);
    fixture.write_stage(digest, valid_body);
    const auto manifest_path = fixture.files.folder.path / "world.json";
    const auto staged_path = fixture.directory / ("r_0_0.json." + digest + ".new");
    const read_only_fixture access{{fixture.files.folder.path, fixture.directory, manifest_path, staged_path}};
    for (const auto& path : access.paths)
        REQUIRE(set_write_access(path, false));

    const auto manifest_time = std::filesystem::last_write_time(manifest_path);
    const auto staged_time = std::filesystem::last_write_time(staged_path);
    const auto probe = as_reader([&] {
        std::ofstream create(fixture.normal, std::ios::binary);
        std::ofstream modify(staged_path, std::ios::binary | std::ios::app);
        if (create || modify)
            return 1;
        file_token_owner capture, world;
        khaoz_tiles_file_world_info info{};
        const auto& path = fixture.files.path;
        auto& refusal = fixture.files.refusal;
        if (khaoz_tiles_capture_world(&path, &capture.token, &refusal) != KHAOZ_OK || refusal.present)
            return 2;
        if (khaoz_tiles_open_world(capture.token, nullptr, &world.token, &info, &refusal) != KHAOZ_OK ||
            refusal.present || info.region_count != 1 || info.plane_count != 1)
            return 3;
        {
            file_token_owner region;
            if (fixture.load(region, info.plane_count) != KHAOZ_OK || refusal.present || fixture.staged != 1)
                return 4;
        }
        file_token_owner reloaded;
        if (fixture.load(reloaded, info.plane_count) != KHAOZ_OK || refusal.present || fixture.staged != 1)
            return 5;
        return 0;
    });
    REQUIRE(probe == 0);
    CHECK(std::distance(std::filesystem::directory_iterator(fixture.files.folder.path),
                        std::filesystem::directory_iterator{}) == 2);
    CHECK(std::distance(std::filesystem::directory_iterator(fixture.directory),
                        std::filesystem::directory_iterator{}) == 1);
    CHECK(std::filesystem::file_size(manifest_path) == content.size());
    CHECK(std::filesystem::file_size(staged_path) == valid_body.size());
    CHECK(std::filesystem::last_write_time(manifest_path) == manifest_time);
    CHECK(std::filesystem::last_write_time(staged_path) == staged_time);
    CHECK(read_test_file(manifest_path) == content);
    CHECK(read_test_file(staged_path) == valid_body);
}

} // namespace
