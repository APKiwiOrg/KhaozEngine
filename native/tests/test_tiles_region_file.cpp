#include "tiles_file_fixture.hpp"

#include "worlddata/tiles/byte_codec.hpp"
#include "worlddata/tiles/file_limits.hpp"

#include <algorithm>
#include <array>
#include <iterator>
#include <ostream>

#ifdef _WIN32
#define NOMINMAX
#include <sddl.h>
#include <windows.h>
#else
#include <sys/wait.h>
#include <unistd.h>
#endif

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

bool set_write_access(const std::filesystem::path& path, bool writable) noexcept {
#ifdef _WIN32
    PSECURITY_DESCRIPTOR descriptor = nullptr;
    const auto* acl = writable ? L"D:(A;;FA;;;WD)" : L"D:(D;;0x00000006;;;WD)(A;;FA;;;WD)";
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(acl, SDDL_REVISION_1, &descriptor, nullptr))
        return false;
    const auto changed =
        SetFileSecurityW(path.c_str(), DACL_SECURITY_INFORMATION | PROTECTED_DACL_SECURITY_INFORMATION, descriptor);
    LocalFree(descriptor);
    return changed != 0;
#else
    using permissions = std::filesystem::perms;
    std::error_code error;
    const bool directory = std::filesystem::is_directory(path, error);
    if (error)
        return false;
    auto access = permissions::owner_read | permissions::group_read | permissions::others_read;
    if (directory)
        access |= permissions::owner_exec | permissions::group_exec | permissions::others_exec;
    if (writable)
        access |= permissions::owner_write;
    std::filesystem::permissions(path, access, error);
    return !error;
#endif
}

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

template <class Read> int as_reader(Read read) {
#ifndef _WIN32
    if (geteuid() == 0) {
        const auto pid = fork();
        if (pid == 0) {
            constexpr auto unprivileged = 65534;
            _exit(setgid(unprivileged) == 0 && setuid(unprivileged) == 0 ? read() : 9);
        }
        int status = 0;
        if (pid < 0 || waitpid(pid, &status, 0) != pid || !WIFEXITED(status))
            return 10;
        return WEXITSTATUS(status);
    }
#endif
    return read();
}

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
    }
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
