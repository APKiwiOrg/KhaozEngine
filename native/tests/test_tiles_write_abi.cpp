#include "fp_test_environment.hpp"
#include "tiles_file_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_region_rows.hpp"
#include "worlddata/tiles/admission.hpp"
#include "worlddata/tiles/byte_codec.hpp"
#include "worlddata/tiles/manifest_write.hpp"
#include "worlddata/tiles/prefab_write.hpp"
#include "worlddata/tiles/row_codec.hpp"
#include "worldstore_checks.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <functional>
#include <iterator>
#include <limits>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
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
    view.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    view.bytes = bytes_of(rows);
    view.count = length(rows);
    return view;
}

std::string encode(const save_rows& value) {
    row_codec::writer out;
    out.number(9, static_cast<std::uint32_t>(value.hashes.size()));
    out.number(10, static_cast<std::uint32_t>(value.markers.size()));
    for (const auto& row : value.hashes) {
        out.number(12, true);
        out.number(13, row.rx);
        out.number(14, row.rz);
        out.string(15, row.hash);
    }
    for (const auto& marker : value.markers) {
        out.number(16, marker.has_value());
        if (!marker)
            continue;
        out.string(17, marker->name);
        out.number(18, marker->x);
        out.number(19, marker->z);
        out.number(20, marker->plane);
        out.tags(21, marker->tags);
    }
    return out.finish();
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

using write_call =
    std::function<khaoz_status(std::uint8_t*, std::uint32_t, khaoz_tiles_file_info*, khaoz_tiles_refusal*)>;

write_call region_call(khaoz_worldstore_token lease, region_coord key) {
    return [=](auto* dst, auto capacity, auto* info, auto* refusal) {
        return khaoz_tiles_write_region(lease, {key.rx, key.rz}, dst, capacity, info, refusal);
    };
}

write_call manifest_call(khaoz_worldstore_token lease, const save_rows& rows = {}) {
    return [lease, encoded = encode(rows)](auto* dst, auto capacity, auto* info, auto* refusal) {
        const auto view = view_of(encoded);
        return khaoz_tiles_write_manifest(lease, &view, dst, capacity, info, refusal);
    };
}

write_call prefab_call(std::string rows) {
    return [encoded = std::move(rows)](auto* dst, auto capacity, auto* info, auto* refusal) {
        const auto view = view_of(encoded);
        return khaoz_tiles_write_prefab(&view, dst, capacity, info, refusal);
    };
}

struct written_file {
    std::string text;
    std::uint64_t lineage;
};

/// Checks the output size, bytes and digest of a write.
written_file ask(const write_call& write, bool region = false) {
    khaoz_tiles_file_info info{};
    khaoz_tiles_refusal refusal{};
    REQUIRE(write(nullptr, 0, &info, &refusal) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    REQUIRE(info.written == 0);
    REQUIRE(info.required != 0);
    std::vector<std::uint8_t> bytes(info.required);
    REQUIRE(write(bytes.data(), info.required, &info, &refusal) == KHAOZ_OK);
    REQUIRE(info.written == bytes.size());
    REQUIRE(info.required == bytes.size());
    written_file result{{bytes.begin(), bytes.end()}, info.lineage};
    if (region)
        CHECK(hash_of(info.sha256) == hash_of(result.text));
    else
        CHECK(test::all_zero(info.sha256));
    return result;
}

/// A world whose files went through the readers for files.
class loaded_world {
  public:
    explicit loaded_world(const std::string& manifest) {
        const std::string_view name = "world.json";
        const khaoz_tiles_manifest_desc input{static_cast<std::uint32_t>(sizeof(input)),
                                              KHAOZ_NATIVE_ABI_VERSION,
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
                                             KHAOZ_NATIVE_ABI_VERSION,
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

/// The field of a refusal in the write family, whose detail it releases.
std::string field_of(const khaoz_tiles_refusal& refusal) {
    std::array<std::uint8_t, 64> bytes{};
    std::uint32_t required = 0;
    REQUIRE(khaoz_tiles_read_refusal(refusal.detail, bytes.data(), 64, &required) == KHAOZ_OK);
    REQUIRE(khaoz_tiles_release_refusal(refusal.detail) == KHAOZ_OK);
    // One field: the count of them, the tag with its type, and the length come before the text.
    constexpr std::size_t header = 12;
    REQUIRE(required > header);
    REQUIRE(bytes[4] == KHAOZ_TILES_FIELD_FIELD);
    return {bytes.begin() + header, bytes.begin() + required};
}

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
        const auto written = ask(region_call(small.lease.token, {0, -1}), true);
        CHECK(written.text == region);
        CHECK(written.lineage == small.context.expected_lineage);
        CHECK(ask(manifest_call(small.lease.token)).text == manifest);

        test::file_fixture target;
        test::file_token_owner lock, next, previous;
        khaoz_tiles_folder_id identity{};
        uint32_t exclusive = 0;
        REQUIRE(khaoz_tiles_lock_world(&target.path, 0, &lock.token, &identity, &exclusive, &target.refusal) ==
                KHAOZ_OK);
        REQUIRE_FALSE(target.refusal.present);
        khaoz_tiles_save_version_input input{};
        input.byte_size = sizeof(input);
        input.abi_version = KHAOZ_NATIVE_ABI_VERSION;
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
        CHECK(test::file_data(disk.token, KHAOZ_TILES_FILE_MANIFEST_BYTES) == manifest);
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
        const auto placed = ask(prefab_call(encode(corner)));
        CHECK(placed.text == fixture("saved-worlds/small/prefab.json"));
        CHECK(placed.lineage == 0);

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
        CHECK(prefab_bytes == placed.text);
    }

    TEST_CASE("AFileByHandComesOutAsTheFrozenEngineSavesIt") {
        const auto by_hand = fixture("tiles/format1/regions/r_-1_0.json");
        loaded_world world(R"({"formatVersion":1,"id":"hand","planeCount":3,"regions":[{"rx":-1,"rz":0,"hash":")" +
                           hash_of(by_hand) + "\"}]}");
        world.load({-1, 0}, by_hand);
        const auto publication = world.publication();
        const auto saved = ask(region_call(publication.lease.token, {-1, 0}), true).text;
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
        const auto manifest = ask(manifest_call(world.lease.token, rows)).text;

        loaded_world files(manifest);
        files.load(origin, ask(region_call(world.lease.token, origin), true).text);
        const auto loaded = files.publication();
        const auto* before = find_region(*world.snapshot, origin);
        const auto* after = find_region(*loaded.snapshot, origin);
        REQUIRE(before != nullptr);
        REQUIRE(after != nullptr);
        CHECK(same_region_rows(*before, *after));
        CHECK(ask(manifest_call(loaded.lease.token, rows)).text == manifest);
    }

    TEST_CASE("AShortBufferGetsTheSizeAndNoByte") {
        test::product_document document;
        const auto world = document.publish(whole_world());
        save_rows rows;
        rows.hashes = {{0, 1, std::nullopt}};
        const std::array writes{std::pair{region_call(world.lease.token, origin), true},
                                std::pair{manifest_call(world.lease.token, rows), false},
                                std::pair{prefab_call(encode(prefab{}, {.field = 192, .bytes = 3})), false}};
        for (const auto& [write, region] : writes) {
            const auto whole = ask(write, region).text;
            std::vector<std::uint8_t> bytes(whole.size() + 1, std::uint8_t{test::canary});
            const auto untouched = bytes;
            khaoz_tiles_file_info info{};
            khaoz_tiles_refusal refusal{};
            test::dirty(info, refusal);
            CHECK(write(bytes.data(), length(whole) - 1, &info, &refusal) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK(bytes == untouched);
            CHECK(info.written == 0);
            CHECK(info.required == whole.size());
            CHECK(test::all_zero(info.sha256));
            CHECK(test::all_zero(refusal));

            // A longer one is fine, and what is past the end stays.
            CHECK(write(bytes.data(), length(whole) + 1, &info, &refusal) == KHAOZ_OK);
            CHECK(info.written == whole.size());
            CHECK(bytes.back() == test::canary);
        }
    }

    TEST_CASE("ARefusalComesBeforeAnyByte") {
        auto input = test::empty_world();
        input.header.plane_height = std::numeric_limits<float>::quiet_NaN();
        input.residents.push_back(test::empty_region({2, 3}));
        test::product_document document;
        const auto world = document.publish(input);
        save_rows rows;
        rows.hashes = {{2, 3, std::nullopt}};
        std::array<std::uint8_t, 4096> bytes{};
        bytes.fill(test::canary);
        const auto refuse = [&](const write_call& write) {
            khaoz_tiles_file_info info{};
            khaoz_tiles_refusal refusal{};
            test::dirty(info, refusal);
            const auto untouched = bytes;
            CHECK(write(bytes.data(), static_cast<std::uint32_t>(bytes.size()), &info, &refusal) == KHAOZ_OK);
            CHECK(bytes == untouched);
            CHECK(test::all_zero(info));
            CHECK(refusal.present == 1);
            CHECK(refusal.has_reason == 1);
            return refusal;
        };

        const auto number = refuse(manifest_call(world.lease.token, rows));
        CHECK(number.family == KHAOZ_TILES_FAMILY_WRITE);
        CHECK(number.reason == KHAOZ_TILES_WRITE_NUMBER_NOT_FINITE);
        CHECK(number.scalar_presence == 0);
        CHECK(field_of(number) == "planeHeight");

        // The far edge of this region would be 2^31, and an item asks for it.
        constexpr region_coord last{33554431, 0};
        auto far_input = test::empty_world();
        far_input.residents.push_back(test::empty_region(last));
        far_input.residents.back().objects.push_back(test::stored_object("oak", {2147483584, 0, 0}));
        test::product_document far_document;
        const auto far_world = far_document.publish(far_input);
        const auto region = refuse(region_call(far_world.lease.token, last));
        CHECK(region.family == KHAOZ_TILES_FAMILY_WRITE);
        CHECK(region.reason == KHAOZ_TILES_WRITE_REGION_PAST_LAST_TILE);
        CHECK(region.scalar_presence == KHAOZ_TILES_HAS_REGION);
        CHECK((region.rx == last.rx && region.rz == last.rz));

        test::check_reason(refuse(region_call(world.lease.token, {9, 9})), KHAOZ_TILES_INCOMPLETE_SCOPE);
    }

    TEST_CASE("ANullMarkerFromThePreviousManifestNamesItsSlot") {
        test::product_document document;
        const auto world = document.publish(test::empty_world());
        row_codec::writer out;
        out.number(9, std::uint32_t{0});
        out.number(10, std::uint32_t{1});
        out.number(16, false);
        const auto rows = out.finish();
        const auto view = view_of(rows);
        khaoz_tiles_file_info info{};
        khaoz_tiles_refusal refusal{};
        test::dirty(info, refusal);
        CHECK(khaoz_tiles_write_manifest(world.lease.token, &view, nullptr, 0, &info, &refusal) == KHAOZ_OK);
        CHECK(test::all_zero(info));
        REQUIRE(refusal.present == 1);
        CHECK(refusal.family == KHAOZ_TILES_FAMILY_WRITE);
        CHECK(refusal.reason == KHAOZ_TILES_WRITE_SLOT_EMPTY);
        CHECK(field_of(refusal) == "markers[0]");
    }

    TEST_CASE("AWriteTakesOnlyWholeRowsOfKnownRegions") {
        auto input = test::empty_world();
        input.header.regions = {manifest_region{5, 0, std::string{}}};
        input.residents.push_back(test::empty_region(origin));
        test::product_document document;
        const auto world = document.publish(input);
        khaoz_tiles_file_info info{};
        khaoz_tiles_refusal refusal{};
        const auto status = [&](const write_call& write) {
            test::dirty(info, refusal);
            const auto result = write(nullptr, 0, &info, &refusal);
            CHECK(test::all_zero(refusal));
            return result;
        };
        const auto hashes = [&](std::vector<manifest_region> rows) {
            return status(manifest_call(world.lease.token, {std::move(rows), {}}));
        };
        CHECK(hashes({{5, 0, std::nullopt}, {0, 0, std::nullopt}}) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(hashes({{5, 0, std::nullopt}, {5, 0, std::nullopt}}) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(hashes({{5, 0, std::nullopt}, {5, 1, std::nullopt}}) == KHAOZ_ERROR_INVALID_ARGUMENT);

        const auto good = encode(save_rows{{{5, 0, std::nullopt}}, {}});
        const auto corner = encode(prefab{}, {.field = 192, .bytes = 1});
        const auto raw = [&](std::string_view rows, bool world_file) {
            const auto view = view_of(rows);
            return status([&](auto* dst, auto capacity, auto* out, auto* refused) {
                return world_file ? khaoz_tiles_write_manifest(world.lease.token, &view, dst, capacity, out, refused)
                                  : khaoz_tiles_write_prefab(&view, dst, capacity, out, refused);
            });
        };
        for (const bool world_file : {true, false}) {
            const std::string& rows = world_file ? good : corner;
            CHECK(raw(rows, world_file) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK(raw(std::string_view(rows).substr(0, rows.size() - 1), world_file) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(raw(rows + '\0', world_file) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(raw({}, world_file) == KHAOZ_ERROR_INVALID_ARGUMENT);
        }

        // A height has two bytes.
        CHECK(raw(encode(prefab{}, {.field = 187, .bytes = 2}), false) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(raw(encode(prefab{}, {.field = 187, .bytes = 3}), false) == KHAOZ_ERROR_INVALID_ARGUMENT);

        auto view = view_of(good);
        const auto described = [&] {
            return status([&](auto* dst, auto capacity, auto* out, auto* refused) {
                return khaoz_tiles_write_manifest(world.lease.token, &view, dst, capacity, out, refused);
            });
        };
        view.abi_version = KHAOZ_NATIVE_ABI_VERSION - 1;
        CHECK(described() == KHAOZ_ERROR_UNSUPPORTED);
        view = view_of(good);
        view.byte_size -= 1;
        CHECK(described() == KHAOZ_ERROR_INVALID_ARGUMENT);
    }

    TEST_CASE("AWriteNeedsALiveLeaseAndStorageOfItsOwn") {
        test::product_document document;
        auto world = document.publish(whole_world());
        const auto rows = encode(save_rows{{{0, 1, std::nullopt}}, {}});
        const auto view = view_of(rows);
        constexpr std::size_t info_at = 0, refusal_at = 64, view_at = 256, bytes_at = 512;
        constexpr std::uint32_t capacity = 64;
        struct places {
            std::size_t info = info_at, refusal = refusal_at, bytes = bytes_at;
        };
        const auto call = [&](places at, bool region) {
            test::arena storage(1024);
            storage.put(view_at, view);
            auto* const info = test::place_in<khaoz_tiles_file_info>(storage, at.info);
            auto* const refusal = test::place_in<khaoz_tiles_refusal>(storage, at.refusal);
            auto* const dst = test::place_in<std::uint8_t>(storage, at.bytes);
            return region ? khaoz_tiles_write_region(world.lease.token, {0, 0}, dst, capacity, info, refusal)
                          : khaoz_tiles_write_manifest(world.lease.token,
                                                       test::place_in<khaoz_tiles_byte_view>(storage, view_at), dst,
                                                       capacity, info, refusal);
        };
        for (const bool region : {true, false}) {
            CHECK(call({}, region) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
            CHECK(call({.info = test::absent}, region) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(call({.refusal = test::absent}, region) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(call({.bytes = test::absent}, region) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(call({.refusal = info_at + 8}, region) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(call({.bytes = info_at + 8}, region) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(call({.bytes = refusal_at + 8}, region) == KHAOZ_ERROR_INVALID_ARGUMENT);
        }
        CHECK(call({.bytes = view_at}, false) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(call({.info = view_at}, false) == KHAOZ_ERROR_INVALID_ARGUMENT);

        khaoz_tiles_file_info info{};
        khaoz_tiles_refusal refusal{};
        CHECK(region_call(document.token(), origin)(nullptr, 0, &info, &refusal) == KHAOZ_ERROR_WRONG_KIND);
        const auto token = world.lease.token;
        REQUIRE(world.lease.release() == KHAOZ_OK);
        CHECK(region_call(token, origin)(nullptr, 0, &info, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
        CHECK(manifest_call(token)(nullptr, 0, &info, &refusal) == KHAOZ_ERROR_STALE_HANDLE);
    }

    TEST_CASE("TheNumbersDoNotDependOnTheFloatingPointModeOfTheCaller") {
        auto input = whole_world();
        input.header.tile_size = std::numeric_limits<float>::denorm_min();
        test::product_document document;
        const auto world = document.publish(input);
        save_rows rows;
        rows.hashes = {{0, 1, std::nullopt}};
        const auto write = manifest_call(world.lease.token, rows);
        const auto expected = ask(write).text;
        CHECK(expected.find("\"tileSize\": 1E-45,") != std::string::npos);

        std::vector<std::uint8_t> bytes(expected.size());
        khaoz_tiles_file_info info{};
        khaoz_tiles_refusal refusal{};
        REQUIRE(test::with_hostile_fp([&] { return write(bytes.data(), length(expected), &info, &refusal); }) ==
                KHAOZ_OK);
        const std::string text(bytes.begin(), bytes.end());
        CHECK(text == expected);
    }
}
