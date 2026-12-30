#include "tiles_file_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_region_rows.hpp"
#include "worlddata/tiles/byte_codec.hpp"
#include "worlddata/tiles/manifest_write.hpp"
#include "worlddata/tiles/prefab_write.hpp"
#include "worlddata/tiles/region_write.hpp"
#include "worlddata/tiles/row_codec.hpp"
#include "worldstore_checks.hpp"

#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <optional>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
namespace test = khaoz::test;

constexpr region_coord origin{0, 0};

std::string fixture(const std::string& path) {
    std::ifstream stream("fixtures/" + path, std::ios::binary);
    REQUIRE(stream.is_open());
    return {std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
}

const std::uint8_t* bytes_of(std::string_view text) {
    const void* data = text.data();
    return static_cast<const std::uint8_t*>(data);
}

void point_at(test::file_fixture& target, const std::filesystem::path& path) {
    const auto name = path.u16string();
    target.units.assign(name.begin(), name.end());
    target.path.path = {target.units.data(), static_cast<std::uint32_t>(target.units.size()), 1, {}};
}

std::uint32_t length(std::string_view text) { return static_cast<std::uint32_t>(text.size()); }

std::string hash_of(std::string_view text) { return digest_hex(sha256(std::as_bytes(std::span(text)))); }

std::string hash_of(const khaoz_tiles_digest256& digest) {
    std::string text;
    for (const auto byte : digest.bytes) {
        constexpr std::string_view digits = "0123456789abcdef";
        text.push_back(digits[byte >> 4U]);
        text.push_back(digits[byte & 0x0fU]);
    }
    return text;
}

khaoz_tiles_byte_view view_of(std::string_view rows) {
    khaoz_tiles_byte_view view{};
    view.byte_size = static_cast<std::uint32_t>(sizeof(view));
    view.abi_version = khaoz_native_abi_version();
    view.bytes = bytes_of(rows);
    view.count = length(rows);
    return view;
}

struct only_layer {
    std::uint32_t field = 0;
    std::size_t bytes = 0;
};

/// A prefab with one plane, which has one layer of zeros or none, and with an empty list of markers.
std::string encode(const prefab& value, only_layer zeros = {}) {
    row_codec::writer out;
    out.string(180, value.name);
    out.number(181, value.width);
    out.number(182, value.height);
    out.number(183, value.plane_count);
    out.number(184, true);
    out.number(185, std::uint32_t{1});
    out.number(186, true);
    for (std::uint32_t field = 187; field <= 192; ++field)
        out.layer(field, field == zeros.field ? std::optional(layer<std::uint8_t>(zeros.bytes)) : std::nullopt);
    out.number(193, value.objects.has_value());
    if (value.objects) {
        out.number(194, static_cast<std::uint32_t>(value.objects->size()));
        for (const auto& row : *value.objects) {
            const auto& object = required_row(row);
            out.number(195, true);
            out.string(196, object.archetype_id);
            out.number(197, object.x);
            out.number(198, object.z);
            out.number(199, object.plane);
            out.number(200, object.rotation);
            out.number(201, object.size_x);
            out.number(202, object.size_z);
            out.tags(203, object.tags);
        }
    }
    out.number(205, true);
    out.number(206, std::uint32_t{0});
    return out.finish();
}

/// A world whose files went through the readers for files.
class loaded_world {
  public:
    explicit loaded_world(const std::string& manifest) {
        const std::string_view name = "world.json";
        const khaoz_tiles_manifest_desc input{static_cast<std::uint32_t>(sizeof(input)),
                                              khaoz_native_abi_version(),
                                              bytes_of(name),
                                              bytes_of(manifest),
                                              length(name),
                                              length(manifest),
                                              KHAOZ_TILES_ORIGINAL,
                                              0};
        khaoz_tiles_refusal refusal{};
        REQUIRE(khaoz_tiles_read_manifest(owner_.token, &input, &info_, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
    }

    void load(region_coord key, const std::string& text) {
        const std::string_view name = "region";
        const khaoz_tiles_region_input input{static_cast<std::uint32_t>(sizeof(input)),
                                             khaoz_native_abi_version(),
                                             bytes_of(name),
                                             bytes_of(text),
                                             length(name),
                                             length(text),
                                             {key.rx, key.rz}};
        khaoz_tiles_refusal refusal{};
        REQUIRE(khaoz_tiles_read_original_region(owner_.token, &input, &info_, &refusal) == KHAOZ_OK);
        REQUIRE(refusal.present == 0);
    }

    [[nodiscard]] test::product_publication publication() const { return {owner_.token, info_}; }

  private:
    test::OwnedWorldDocument owner_;
    khaoz_tiles_publication_info info_{};
};

/// One region with every kind of row, in the shape that a load gives, and one that stays unloaded.
test::product_input whole_world() {
    auto input = test::empty_world(2);
    input.header.id = std::string("whole");
    input.header.display_name = std::string("Whole \xe4\xb8\x96");
    input.header.plane_height = 0.1F;
    input.header.next_object_id = 9;
    input.header.regions = {manifest_region{0, 1, std::string{}}};
    auto& body = input.residents.emplace_back(test::empty_region(origin, 2));
    for (auto& plane : body.planes) {
        test::set_tile(plane.heights, 1, -300);
        test::set_tile(plane.underlay, 2, 0xfbef);
        test::set_tile(plane.overlay, 3, 7);
        test::set_tile(plane.overlay_shape, 4, 2);
        test::set_tile(plane.overlay_rotation, 5, 3);
        test::set_tile(plane.settings, 6, 255);
    }
    auto object = test::stored_object(std::string("crate"), {3, 4, 1}, 3);
    object.tags = manifest_text_rows{std::string("loot"), std::nullopt};
    body.objects.emplace_back(object);
    body.markers.emplace_back(manifest_marker{std::string("spawn+"), 1, 2, 0, manifest_text_rows{std::string("t")}});
    return input;
}

} // namespace

TEST_SUITE("tiles_write_abi") {
    TEST_CASE("TheFilesOfTheFrozenEngineComeOutAsTheyWentIn") {
        const auto manifest = fixture("saved-worlds/small/world/world.json");
        const auto region = fixture("saved-worlds/small/world/regions/r_0_-1.json");
        loaded_world world(manifest);
        world.load({0, -1}, region);
        const auto small = world.publication();
        test::file_fixture target;
        test::file_token_owner lock, next, previous;
        khaoz_tiles_folder_id identity{};
        uint32_t exclusive = 0;
        REQUIRE(khaoz_tiles_lock_world(&target.path, 0, &lock.token, &identity, &exclusive, &target.refusal) ==
                KHAOZ_OK);
        REQUIRE_FALSE(target.refusal.present);
        khaoz_tiles_save_version_input input{};
        input.byte_size = sizeof(input);
        input.abi_version = khaoz_native_abi_version();
        input.lease = small.lease.token;
        input.expected_lineage = small.context.expected_lineage;
        input.flags = KHAOZ_TILES_SAVE_CREATE;
        khaoz_tiles_save_prepared prepared{};
        REQUIRE(khaoz_tiles_plan_version_save(lock.token, &input, &prepared, &target.refusal) == KHAOZ_OK);
        test::file_token_owner plan;
        plan.token = prepared.plan;
        next.token = prepared.next_world;
        previous.token = prepared.previous_world;
        CAPTURE(target.refusal.reason);
        REQUIRE_FALSE(target.refusal.present);
        REQUIRE(plan.token);
        khaoz_tiles_save_reply reply{};
        REQUIRE(khaoz_tiles_commit_save(plan.token, &reply) == KHAOZ_OK);
        target.refusal = reply.refusal;
        REQUIRE(reply.outcome == static_cast<uint32_t>(KHAOZ_TILES_SAVE_SAVED));
        REQUIRE_FALSE(target.refusal.present);
        CHECK(khaoz_tiles_commit_save(plan.token, &reply) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(khaoz_tiles_release_file(plan.token) == KHAOZ_OK);
        CHECK(khaoz_tiles_release_file(std::exchange(plan.token, 0)) == KHAOZ_ERROR_STALE_HANDLE);

        test::file_token_owner disk;
        target.capture(disk);
        const auto extent = length(manifest);
        std::vector<std::uint8_t> buffer(extent + 1, test::canary);
        const auto untouched = buffer;
        std::uint32_t required = 0;
        CHECK(khaoz_tiles_file_data(disk.token, KHAOZ_TILES_FILE_MANIFEST_BYTES, buffer.data(), extent - 1,
                                    &required) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(required == extent);
        CHECK(buffer == untouched);
        REQUIRE(khaoz_tiles_file_data(disk.token, KHAOZ_TILES_FILE_MANIFEST_BYTES, buffer.data(), extent + 1,
                                      &required) == KHAOZ_OK);
        CHECK(required == extent);
        CHECK(buffer.back() == test::canary);
        CHECK(std::string(buffer.begin(), buffer.end() - 1) == manifest);
        std::ifstream saved_region(target.folder.path / "regions" / "r_0_-1.json", std::ios::binary);
        REQUIRE(saved_region.is_open());
        const std::string saved_bytes{std::istreambuf_iterator<char>(saved_region), std::istreambuf_iterator<char>()};
        CHECK(saved_bytes == region);

        prefab corner;
        corner.name = std::string("corner");
        corner.width = 4;
        corner.height = 3;
        corner.plane_count = 1;
        corner.objects = {prefab_object{std::string("crate"), 2, 1, 0, 1, 1, 1,
                                        manifest_text_rows{std::string("loot"), std::string("tier \"2\"")}},
                          prefab_object{std::string("wall"), 1, 1, 0, 0, 1, 1, std::nullopt}};
        const auto prefab_path = target.folder.path / "nested" / "prefab.json";
        point_at(target, prefab_path);
        const auto rows = encode(corner);
        const auto view = view_of(rows);
        REQUIRE(khaoz_tiles_save_prefab(&target.path, &view, &reply) == KHAOZ_OK);
        target.refusal = reply.refusal;
        REQUIRE(reply.outcome == static_cast<std::uint32_t>(KHAOZ_TILES_SAVE_SAVED));
        std::ifstream prefab_disk(prefab_path, std::ios::binary);
        REQUIRE(prefab_disk.is_open());
        const std::string prefab_bytes{std::istreambuf_iterator<char>(prefab_disk), std::istreambuf_iterator<char>()};
        CHECK(prefab_bytes == fixture("saved-worlds/small/prefab.json"));
    }

    TEST_CASE("AFileByHandComesOutAsTheFrozenEngineSavesIt") {
        const auto by_hand = fixture("tiles/format1/regions/r_-1_0.json");
        loaded_world world(R"({"formatVersion":1,"id":"hand","planeCount":3,"regions":[{"rx":-1,"rz":0,"hash":")" +
                           hash_of(by_hand) + "\"}]}");
        world.load({-1, 0}, by_hand);
        const auto publication = world.publication();
        refusal_detail error;
        const auto saved = write_region_file(*publication.snapshot, {-1, 0}, error);
        CHECK(saved.size() == 60613);
        CHECK(hash_of(saved) == "1b989ad34abe12489aaa25835a7b0b46cffa949d4aa087aa1c8da1361f435a50");
        const auto* body = find_region(*publication.snapshot, {-1, 0});
        REQUIRE(body);
        test::handover_rows blocks;
        const auto& region = blocks.add_loaded(*body);
        khaoz_tiles_digest256 digest{};
        khaoz_tiles_refusal refusal{};
        CHECK(khaoz_tiles_hash_region_blocks(&region, &digest, &refusal) == KHAOZ_OK);
        CHECK_FALSE(refusal.present);
        CHECK(hash_of(digest) == "1b989ad34abe12489aaa25835a7b0b46cffa949d4aa087aa1c8da1361f435a50");
    }

    TEST_CASE("A prefab that cannot be loaded leaves the previous file whole") {
        test::file_fixture target;
        const auto path = target.folder.path / "prefab.json";
        point_at(target, path);
        const auto old = fixture("saved-worlds/small/prefab.json");
        files::test::put_file(path, old);

        prefab invalid;
        invalid.name = std::string("invalid");
        invalid.width = 0;
        invalid.height = invalid.plane_count = 1;
        const auto rows = encode(invalid);
        const auto view = view_of(rows);
        khaoz_tiles_save_reply reply{};
        REQUIRE(khaoz_tiles_save_prefab(&target.path, &view, &reply) == KHAOZ_OK);
        target.refusal = reply.refusal;
        CHECK(reply.outcome == static_cast<std::uint32_t>(KHAOZ_TILES_SAVE_REFUSED));
        CHECK(target.refusal.reason == static_cast<std::uint32_t>(KHAOZ_TILES_REASON_PREFAB_SIZE_NON_POSITIVE));
        std::ifstream disk(path, std::ios::binary);
        REQUIRE(disk.is_open());
        const std::string bytes{std::istreambuf_iterator<char>(disk), std::istreambuf_iterator<char>()};
        CHECK(bytes == old);
        CHECK(std::ranges::distance(std::filesystem::directory_iterator(target.folder.path)) == 1);
    }

    TEST_CASE("ALoadGivesTheWorldThatWasWritten") {
        auto input = whole_world();
        save_rows rows;
        rows.hashes = {{0, 1, std::string("unloaded")}};
        rows.markers = {manifest_marker{std::string("far"), 0, 64, 1, std::nullopt}};
        test::product_document document;
        const auto world = document.publish(input);
        refusal_detail error;
        const auto manifest = write_manifest_file(*world.snapshot, rows, error);

        loaded_world files(manifest);
        files.load(origin, write_region_file(*world.snapshot, origin, error));
        const auto loaded = files.publication();
        const auto* before = find_region(*world.snapshot, origin);
        const auto* after = find_region(*loaded.snapshot, origin);
        REQUIRE(before != nullptr);
        REQUIRE(after != nullptr);
        CHECK(same_region_rows(*before, *after));
        CHECK(write_manifest_file(*loaded.snapshot, rows, error) == manifest);
    }

    TEST_CASE("A manifest encoder names a missing carried marker slot") {
        test::product_document document;
        const auto world = document.publish(test::empty_world());
        const save_rows rows{{}, {std::nullopt}};
        refusal_detail error;
        REQUIRE_THROWS_AS(static_cast<void>(write_manifest_file(*world.snapshot, rows, error)), write_refused);
        CHECK(error.write_reason == KHAOZ_TILES_WRITE_SLOT_EMPTY);
        CHECK(error.field == "markers[0]");
    }

    TEST_CASE("A manifest encoder takes one hash per known region") {
        auto input = test::empty_world();
        constexpr region_coord known{5, 0};
        input.header.regions = {manifest_region{known.rx, known.rz, std::string{}}};
        input.residents.push_back(test::empty_region(origin));
        test::product_document document;
        const auto world = document.publish(input);
        save_rows rows{{{known.rx, known.rz, std::nullopt}, {origin.rx, origin.rz, std::nullopt}}, {}};
        refusal_detail error;
        REQUIRE_FALSE(write_manifest_file(*world.snapshot, rows, error).empty());
        rows.hashes.back() = rows.hashes.front();
        CHECK_THROWS_AS(static_cast<void>(write_manifest_file(*world.snapshot, rows, error)), invalid_manifest_row);
        ++rows.hashes.back().rz;
        CHECK_THROWS_AS(static_cast<void>(write_manifest_file(*world.snapshot, rows, error)), invalid_manifest_row);
    }

    TEST_CASE("Prefab saving requires a complete supported row stream") {
        prefab single_cell;
        single_cell.width = single_cell.height = single_cell.plane_count = 1;
        auto encoded = encode(single_cell, {.field = 192, .bytes = 1});
        auto expected = static_cast<khaoz_status>(KHAOZ_ERROR_INVALID_ARGUMENT);
        bool stale_abi = false, short_descriptor = false;
        SUBCASE("A row is truncated") { encoded.pop_back(); }
        SUBCASE("Bytes follow the last row") { encoded.push_back('\0'); }
        SUBCASE("The row stream is empty") { encoded.clear(); }
        SUBCASE("A height element is incomplete") { encoded = encode(single_cell, {.field = 187, .bytes = 3}); }
        SUBCASE("The descriptor version is unsupported") {
            stale_abi = true;
            expected = KHAOZ_ERROR_UNSUPPORTED;
        }
        SUBCASE("The descriptor is too short") { short_descriptor = true; }
        auto view = view_of(encoded);
        if (stale_abi)
            --view.abi_version;
        if (short_descriptor)
            --view.byte_size;

        test::file_fixture target;
        const auto path = target.folder.path / "prefab.json";
        point_at(target, path);
        const auto old = fixture("saved-worlds/small/prefab.json");
        files::test::put_file(path, old);
        khaoz_tiles_save_reply reply{};
        test::dirty(reply);
        CHECK(khaoz_tiles_save_prefab(&target.path, &view, &reply) == expected);
        CHECK(test::all_zero(reply));
        std::ifstream disk(path, std::ios::binary);
        REQUIRE(disk.is_open());
        const std::string bytes{std::istreambuf_iterator<char>(disk), std::istreambuf_iterator<char>()};
        CHECK(bytes == old);
        CHECK(std::ranges::distance(std::filesystem::directory_iterator(target.folder.path)) == 1);
    }

    TEST_CASE("A prefab save leaves overlapping reply storage untouched") {
        test::file_fixture target;
        point_at(target, target.folder.path / "prefab.json");
        constexpr std::size_t descriptor_at = 0, bytes_at = 256;
        auto reply_at = descriptor_at;
        SUBCASE("The reply overlaps the row descriptor") {}
        SUBCASE("The reply overlaps the row data") { reply_at = bytes_at; }
        test::arena storage(512);
        khaoz_tiles_byte_view view{sizeof(view), khaoz_native_abi_version(), storage.at<std::uint8_t>(bytes_at), 16, 0};
        storage.put(descriptor_at, view);
        const auto before = storage.bytes();
        CHECK(khaoz_tiles_save_prefab(&target.path, storage.at<khaoz_tiles_byte_view>(descriptor_at),
                                      storage.at<khaoz_tiles_save_reply>(reply_at)) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(storage.bytes() == before);
        CHECK(std::filesystem::is_empty(target.folder.path));
    }
}
