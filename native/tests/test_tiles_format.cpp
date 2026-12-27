#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_region_draft.hpp"
#include "worlddata/store/document.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/tiles/admission.hpp"
#include "worlddata/tiles/byte_codec.hpp"
#include "worlddata/tiles/catalog_rows.hpp"
#include "worlddata/tiles/manifest_rows.hpp"
#include "worlddata/tiles/region_rows.hpp"
#include "worldstore_checks.hpp"
#include "worldstore_test_document.hpp"

#include <algorithm>
#include <array>
#include <cstring>
#include <ostream>
#include <type_traits>
#include <utility>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
using namespace khaoz::test;

const uint8_t* format_bytes(std::string_view text) {
    const void* ptr = text.data();
    return static_cast<const uint8_t*>(ptr);
}

uint32_t length(std::string_view text) { return static_cast<uint32_t>(text.size()); }

std::string hash_of(std::string_view bytes) { return digest_hex(sha256(std::as_bytes(std::span(bytes)))); }

struct format_fixture {
    OwnedWorldDocument owner;
    uint64_t read_id{};
    khaoz_tiles_publication_info info{};
    khaoz_tiles_refusal error{};

    ~format_fixture() {
        if (error.detail)
            khaoz_tiles_release_refusal(error.detail);
    }

    void start(std::string_view json) {
        khaoz_tiles_manifest_desc input{static_cast<uint32_t>(sizeof(input)),
                                        KHAOZ_NATIVE_ABI_VERSION,
                                        format_bytes("world.json"),
                                        format_bytes(json),
                                        10,
                                        length(json),
                                        KHAOZ_TILES_ORIGINAL,
                                        0};
        REQUIRE(khaoz_tiles_read_manifest(owner.token, &input, &info, &error) == KHAOZ_OK);
        REQUIRE(error.present == 0);
        read_id = info.lineage;
        REQUIRE(read_id != 0);
        CHECK(read_id != owner.token);
        CHECK(info.selection == KHAOZ_TILES_NONE);
        CHECK(info.binding == 0);
    }

    void load(std::string_view bytes, int32_t rx) {
        khaoz_tiles_region_input input{static_cast<uint32_t>(sizeof(input)),
                                       KHAOZ_NATIVE_ABI_VERSION,
                                       format_bytes("body"),
                                       format_bytes(bytes),
                                       4,
                                       length(bytes),
                                       {rx, 0}};
        REQUIRE(khaoz_tiles_read_original_region(owner.token, &input, &info, &error) == KHAOZ_OK);
        REQUIRE(error.present == 0);
        CHECK(info.lineage == read_id);
        CHECK(info.selection == KHAOZ_TILES_NONE);
    }

    uint64_t retain(RetainedLease& lease) const {
        khaoz_worldstore_lease_info held{};
        REQUIRE(khaoz_worldstore_lease_current(owner.token, &held) == KHAOZ_OK);
        lease.token = held.lease;
        return held.generation;
    }
};

uint8_t* format_storage(void* value) { return static_cast<uint8_t*>(value); }

template <class B, class C, class Copy>
void check_copy_aliases(B& buffers, C& counts, khaoz_tiles_refusal& refusal, Copy copy) {
    for (bool first : {true, false}) {
        for (bool overlap_counts : {true, false}) {
            CAPTURE(first);
            CAPTURE(overlap_counts);
            counts.lineage = 0xa500;
            refusal.family = 0x5a;
            auto* span = overlap_counts ? format_storage(&counts.lineage) + 1 : &refusal.family;
            buffers = first ? B{span, nullptr, 1, 0} : B{nullptr, span, 0, 1};
            CHECK(copy() == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(counts.lineage == (overlap_counts ? 0xa500U : 0U));
            CHECK(refusal.family == (overlap_counts ? 0 : 0x5a));
        }
    }
    buffers = {};
}

TEST_CASE("AReaderLineageCannotWriteFileData" * doctest::test_suite("tiles_format")) {
    OwnedWorldDocument donor, target;
    constexpr std::string_view body = R"({"rx":0,"rz":0,"planes":[null],"objects":[],"markers":[]})";
    const auto hash = tiles::digest_hex(sha256(std::as_bytes(std::span(body))));
    const auto json =
        R"({"formatVersion":1,"id":"w","planeCount":1,"regions":[{"rx":0,"rz":0,"hash":")" + hash + R"("}]})";
    const khaoz_tiles_manifest_desc manifest{static_cast<uint32_t>(sizeof(manifest)),
                                             KHAOZ_NATIVE_ABI_VERSION,
                                             format_bytes("world"),
                                             format_bytes(json.data()),
                                             5,
                                             static_cast<uint32_t>(json.size()),
                                             KHAOZ_TILES_ORIGINAL,
                                             0};
    const khaoz_tiles_region_input region{static_cast<uint32_t>(sizeof(region)),
                                          KHAOZ_NATIVE_ABI_VERSION,
                                          format_bytes("body"),
                                          format_bytes(body.data()),
                                          4,
                                          static_cast<uint32_t>(body.size()),
                                          {0, 0}};
    const khaoz_tiles_catalog_source source{static_cast<uint32_t>(sizeof(source)),
                                            KHAOZ_NATIVE_ABI_VERSION,
                                            format_bytes("source"),
                                            format_bytes("{}"),
                                            6,
                                            2,
                                            1,
                                            0};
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
        const auto base = head_generation(target.token);
        REQUIRE(with_hostile_fp([&] { return call(counts.lineage); }) == KHAOZ_ERROR_WRONG_KIND);
        REQUIRE(head_generation(donor.token) == before);
        REQUIRE(head_generation(target.token) == base);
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
    }
}

TEST_CASE("FileWritersRequireDisjointPublicationOutputs" * doctest::test_suite("tiles_format")) {
    OwnedWorldDocument doc;
    const auto verify = [&](auto submit) {
        khaoz_tiles_publication_info info{};
        khaoz_tiles_refusal error{};
        info.lineage = 47;
        CHECK(submit(&info, nullptr) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(info.lineage == 0);
        error.present = 1;
        CHECK(submit(nullptr, &error) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(error.present == 0);

        REQUIRE(submit(&info, &error) == KHAOZ_OK);
        CHECK(info.lineage != 0);
        CHECK(info.lineage != doc.token);
        CHECK(error.present == 0);

        constexpr size_t offset = alignof(khaoz_tiles_refusal);
        alignas(khaoz_tiles_publication_info) alignas(khaoz_tiles_refusal)
            std::array<std::byte, offset + sizeof(khaoz_tiles_refusal)>
                storage{};
        storage.fill(std::byte{0xA5});
        const auto before = storage;
        void* first = storage.data();
        void* second = storage.data() + offset;
        CHECK(submit(static_cast<khaoz_tiles_publication_info*>(first), static_cast<khaoz_tiles_refusal*>(second)) ==
              KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(storage == before);
    };
    const auto verify_input = [&](const auto& input, auto submit) {
        using input_type = std::remove_cvref_t<decltype(input)>;
        constexpr size_t offset = alignof(khaoz_tiles_publication_info);
        alignas(input_type) alignas(khaoz_tiles_publication_info)
            std::array<std::byte, offset + sizeof(input_type) + sizeof(khaoz_tiles_publication_info)>
                storage{};
        std::memcpy(storage.data(), &input, sizeof(input_type));
        const auto before = storage;
        khaoz_tiles_refusal error{};
        error.present = 1;
        const void* described = storage.data();
        void* published = storage.data() + offset;
        CHECK(submit(static_cast<const input_type*>(described), static_cast<khaoz_tiles_publication_info*>(published),
                     &error) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(storage == before);
        CHECK(error.present == 0);
    };
    SUBCASE("catalog source") {
        format_fixture file;
        file.start(R"({"formatVersion":1,"id":"catalog"})");
        REQUIRE(khaoz_tiles_begin_catalog(file.owner.token, 1, &file.info, &file.error) == KHAOZ_OK);
        REQUIRE_FALSE(file.error.present);
        const khaoz_tiles_catalog_source source{static_cast<uint32_t>(sizeof(source)),
                                                KHAOZ_NATIVE_ABI_VERSION,
                                                format_bytes("a"),
                                                format_bytes("{}"),
                                                1,
                                                2,
                                                1,
                                                0};
        SUBCASE("descriptor") {
            verify_input(source, [&](auto input, auto info, auto error) {
                return khaoz_tiles_load_catalog_source(file.owner.token, 0, input, info, error);
            });
        }
        SUBCASE("file name in publication") {
            auto aliased = source;
            file.info.lineage = 's';
            file.error.present = 77;
            aliased.name = format_storage(&file.info.lineage);
            CHECK(khaoz_tiles_load_catalog_source(file.owner.token, 0, &aliased, &file.info, &file.error) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(file.info.lineage == 's');
            CHECK(file.error.present == 0);
        }
        SUBCASE("json in refusal") {
            auto aliased = source;
            std::memcpy(&file.error.reason, "{}", 2);
            aliased.bytes = format_storage(&file.error.reason);
            CHECK(khaoz_tiles_load_catalog_source(file.owner.token, 0, &aliased, &file.info, &file.error) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(std::memcmp(&file.error.reason, "{}", 2) == 0);
            CHECK(file.info.lineage == 0);
            if (file.error.detail)
                REQUIRE(khaoz_tiles_release_refusal(std::exchange(file.error.detail, 0)) == KHAOZ_OK);
        }
        REQUIRE(khaoz_tiles_load_catalog_source(file.owner.token, 0, &source, &file.info, &file.error) == KHAOZ_OK);
        CHECK(file.error.family == KHAOZ_TILES_FAMILY_ADMISSION);
        CHECK(file.error.reason == KHAOZ_TILES_CATALOG_NOT_BUILDING);
    }
    SUBCASE("original file spans") {
        const auto check = [](auto input, auto submit) {
            khaoz_tiles_publication_info info{};
            khaoz_tiles_refusal refusal{};
            info.lineage = 'w';
            refusal.present = 55;
            input.path = format_storage(&info.lineage);
            input.path_bytes = 1;
            CHECK(submit(&input, &info, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(info.lineage == 'w');
            CHECK(refusal.present == 0);
            input.path = format_bytes("w");
            input.bytes = &refusal.family;
            input.count = 1;
            refusal.family = 37;
            info.lineage = 47;
            CHECK(submit(&input, &info, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.family == 37);
            CHECK(info.lineage == 0);
        };
        khaoz_tiles_manifest_desc manifest_input{};
        manifest_input.byte_size = static_cast<uint32_t>(sizeof(manifest_input));
        manifest_input.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        check(manifest_input,
              [](auto input, auto info, auto refusal) { return khaoz_tiles_read_manifest(0, input, info, refusal); });
        khaoz_tiles_region_input region_input{};
        region_input.byte_size = static_cast<uint32_t>(sizeof(region_input));
        region_input.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        check(region_input, [](auto input, auto info, auto refusal) {
            return khaoz_tiles_read_original_region(0, input, info, refusal);
        });
    }
    SUBCASE("manifest") {
        constexpr std::string_view json = R"({"formatVersion":1,"id":"world"})";
        const khaoz_tiles_manifest_desc desc{static_cast<uint32_t>(sizeof(desc)),
                                             KHAOZ_NATIVE_ABI_VERSION,
                                             format_bytes("world.json"),
                                             format_bytes(json),
                                             10,
                                             length(json),
                                             KHAOZ_TILES_ORIGINAL,
                                             0};
        verify_input(desc, [&](auto input, auto info, auto error) {
            return khaoz_tiles_read_manifest(doc.token, input, info, error);
        });
        verify([&](auto info, auto error) { return khaoz_tiles_read_manifest(doc.token, &desc, info, error); });
    }
}

TEST_CASE("OriginalRowsMatchFrozenMetadataAndNoncanonicalRegion" * doctest::test_suite("tiles_format")) {
    std::ifstream stream("fixtures/tiles/inventory.json", std::ios::binary);
    REQUIRE(stream.is_open());
    const std::string inventory{std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
    const auto get = [](json::node obj, std::string_view key) {
        return obj.find(key, json::duplicate_policy::refuse, json::name_matching::exact).value;
    };
    unsigned checked = 0;
    const auto check_copies = [&](const khaoz::fp::FpScope&, json::node root) {
        get(root, "common").for_each_element([&](size_t, json::node entry) {
            auto step = get(entry, "step").number_text();
            if (step != "4001" && step != "5001")
                return;
            const auto input = trace::unhex(get(entry, "input").string());
            const auto expected = trace::unhex(get(entry, "expected").string()).substr(4);
            format_fixture file;
            RetainedLease lease;
            if (step == "4001") {
                file.start(input);
                file.retain(lease);
                khaoz_tiles_manifest_counts counts{};
                khaoz_tiles_manifest_buffers buffer{};
                const auto copy = [&] { return khaoz_tiles_copy_manifest(lease.token, &buffer, &counts, &file.error); };
                check_copy_aliases(buffer, counts, file.error, copy);
                REQUIRE(copy() == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
                REQUIRE(counts.loaded_required == 3);
                std::vector<uint8_t> rows(counts.rows_required, 77), flags(counts.loaded_required, 77);
                buffer = {rows.data(), flags.data(), counts.rows_required, counts.loaded_required - 1};
                CHECK(copy() == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
                CHECK(counts.rows_written == 0);
                CHECK(counts.loaded_written == 0);
                CHECK(std::ranges::count(rows, 77) == static_cast<ptrdiff_t>(rows.size()));
                CHECK(std::ranges::count(flags, 77) == 3);
                ++buffer.loaded_capacity;
                REQUIRE(copy() == KHAOZ_OK);
                CHECK(counts.lineage == file.read_id);
                CHECK(counts.loaded_written == 3);
                CHECK(std::ranges::count(flags, 0) == 3);
                CHECK(std::string(rows.begin(), rows.end()) == expected);
            } else {
                trace::row_reader reader(std::as_bytes(std::span(input)));
                const auto size = reader.block().size();
                file.start(std::string_view(input).substr(4, size));
                const auto body = std::string_view(input).substr(4 + size);
                file.load(body, -1);
                const auto loaded = file.info.generation;
                file.load(body, -1);
                CHECK(file.info.generation == loaded);
                file.retain(lease);
                khaoz_tiles_region_counts counts{};
                khaoz_tiles_region_buffers buffer{};
                const auto copy = [&] {
                    return khaoz_tiles_read_region(lease.token, {-1, 0}, &buffer, &counts, &file.error);
                };
                check_copy_aliases(buffer, counts, file.error, copy);
                REQUIRE(copy() == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
                REQUIRE(counts.hash_required == 64);
                std::vector<uint8_t> rows(counts.rows_required, 77), hash(64, 77);
                buffer = {rows.data(), hash.data(), counts.rows_required, 63};
                CHECK(copy() == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
                CHECK(counts.rows_written == 0);
                CHECK(counts.hash_written == 0);
                CHECK(std::ranges::count(rows, 77) == static_cast<ptrdiff_t>(rows.size()));
                CHECK(std::ranges::count(hash, 77) == 64);
                ++buffer.hash_capacity;
                buffer.hash = buffer.rows;
                CHECK(copy() == KHAOZ_ERROR_INVALID_ARGUMENT);
                CHECK(counts.rows_required == 0);
                buffer.hash = hash.data();
                REQUIRE(copy() == KHAOZ_OK);
                CHECK(counts.lineage == file.read_id);
                CHECK(counts.hash_written == 64);
                CHECK(std::string(hash.begin(), hash.end()) == hash_of(body));
                CHECK(counts.verified_original == 1);
                CHECK(counts.canonical_valid == 0);
                region_block decoded;
                uint64_t revision{};
                REQUIRE(decode_region_rows(std::string(rows.begin(), rows.end()), decoded, revision));
                CHECK(revision == file.info.generation);
                CHECK(encode_region_rows(decoded) == expected);
            }
            ++checked;
        });
    };
    REQUIRE(json::reader::read(inventory, check_copies));
    CHECK(checked == 2);
}

TEST_CASE("StagedManifestOwnsHashAndMembershipBeforeParsing" * doctest::test_suite("tiles_format")) {
    format_fixture file;
    const RestoreFpEnvironment restore;
    set_upward_with_flush();
    const auto before = observe_fp();
    const auto flags = seed_fp_exceptions();
    file.start(R"({"formatVersion":1,"id":"w","regions":[{"rx":-1,"hash":"AbC"}]})");
    const auto generation = file.info.generation;
    const auto matching = hash_of("{");
    struct extended {
        khaoz_tiles_region_input input;
        const uint8_t* hash;
        uint32_t count;
    } desc{{static_cast<uint32_t>(sizeof(extended)),
            KHAOZ_NATIVE_ABI_VERSION,
            format_bytes("path"),
            format_bytes("{"),
            4,
            1,
            {-1, 0}},
           format_bytes(matching),
           length(matching)};
    const auto submit = [&] {
        return khaoz_tiles_read_original_region(file.owner.token, &desc.input, &file.info, &file.error);
    };
    CHECK(submit() == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(file.error.present == 0);
    desc.input.byte_size = static_cast<uint32_t>(sizeof(desc.input));
    REQUIRE(submit() == KHAOZ_OK);
    REQUIRE(file.error.reason == KHAOZ_TILES_REASON_REGION_HASH_MISMATCH);
    uint32_t size{};
    REQUIRE(khaoz_tiles_read_refusal(file.error.detail, nullptr, 0, &size) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    std::vector<uint8_t> details(size);
    REQUIRE(khaoz_tiles_read_refusal(file.error.detail, details.data(), size, &size) == KHAOZ_OK);
    trace::row_reader fields(std::as_bytes(std::span(details)));
    bool found = false;
    for (auto n = fields.word(); n != 0; --n) {
        const auto header = fields.word();
        const auto value = fields.block();
        if ((header & 0xffffU) == KHAOZ_TILES_FIELD_EXPECTED_HASH) {
            CHECK(trace::field_bits(value) == "416243");
            found = true;
        }
    }
    CHECK(found);
    REQUIRE(khaoz_tiles_release_refusal(std::exchange(file.error.detail, 0)) == KHAOZ_OK);
    desc.input.requested.rx = 1;
    REQUIRE(submit() == KHAOZ_OK);
    CHECK(file.error.present == 1);
    CHECK(file.error.has_reason == 1);
    CHECK(file.error.reason == KHAOZ_TILES_REASON_REGION_MISSING);
    CHECK(file.error.rx == 1);
    CHECK(file.info.generation == 0);
    RetainedLease held;
    CHECK(file.retain(held) == generation);
    check_fp_unchanged(before, flags);
}

TEST_CASE("WholeCopyRejectsPartialAndKeepsUnchangedRevisionAfterDestruction" * doctest::test_suite("tiles_format")) {
    RetainedLease held;
    uint64_t revision{}, lineage{};
    {
        format_fixture file;
        const std::string first = R"({"rx":-1,"planes":[null]})", second = R"({"rx":2,"planes":[null]})";
        file.start(R"({"formatVersion":1,"id":"w","planeCount":1,"regions":[{"rx":-1,"hash":")" + hash_of(first) +
                   R"("},{"rx":2,"hash":")" + hash_of(second) + R"("}]})");
        file.load(first, -1);
        revision = file.info.generation;
        lineage = file.info.lineage;
        file.load(second, 2);
        CHECK(file.retain(held) > revision);
        khaoz::test::region_draft partial;
        partial.coord.rx = -1;
        partial.planes.emplace_back().coverage = 1;
        partial.objects_covered = partial.markers_covered = false;
        std::shared_ptr<document> writer;
        REQUIRE(acquire_document(file.owner.token, writer) == KHAOZ_OK);
        const auto key = tile_key(region_kind, {-1, 0});
        constexpr auto cause = change_cause::edit;
        auto& admitted = writer->draft<admission_block>(tile_key(admission_kind), cause).value.regions.at(key);
        admitted.planes.front() = 1;
        admitted.objects = admitted.markers = admitted.canonical = admitted.verified_original = false;
        writer->draft<region_block>(key, cause) = store_region(partial);
        CHECK(writer->publish()->generation() > revision);
        RetainedLease scoped;
        file.retain(scoped);
        khaoz_tiles_region_counts counts{};
        khaoz_tiles_region_buffers buffer{};
        REQUIRE(khaoz_tiles_read_region(scoped.token, {-1, 0}, &buffer, &counts, &file.error) == KHAOZ_OK);
        CHECK(file.error.family == KHAOZ_TILES_FAMILY_ADMISSION);
        CHECK(file.error.reason == KHAOZ_TILES_UNCOVERED_FIELD);
        CHECK(file.error.detail != 0);
        CHECK(counts.rows_required == 0);
    }
    khaoz_tiles_refusal error{};
    khaoz_tiles_region_counts counts{};
    khaoz_tiles_region_buffers buffer{};
    REQUIRE(khaoz_tiles_read_region(held.token, {-1, 0}, &buffer, &counts, &error) ==
            KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    std::vector<uint8_t> rows(counts.rows_required), hash(counts.hash_required);
    buffer = {rows.data(), hash.data(), counts.rows_required, counts.hash_required};
    REQUIRE(khaoz_tiles_read_region(held.token, {-1, 0}, &buffer, &counts, &error) == KHAOZ_OK);
    CHECK(error.present == 0);
    CHECK(counts.lineage == lineage);
    CHECK(counts.key.rx == -1);
    CHECK(counts.key.rz == 0);
    CHECK(counts.revision == revision);
    CHECK(counts.rows_written == rows.size());
}

struct catalog_fixture : format_fixture {
    catalog_fixture() { start(R"({"formatVersion":1,"id":"test"})"); }

    void begin(uint32_t count) {
        REQUIRE(khaoz_tiles_begin_catalog(owner.token, count, &info, &error) == KHAOZ_OK);
        REQUIRE_FALSE(error.present);
        CHECK(info.lineage == read_id);
        CHECK(info.selection == KHAOZ_TILES_BUILDING);
        CHECK(info.binding == 0);
    }

    void append(uint32_t ordinal, std::string_view json = "{}", bool file = true) {
        const khaoz_tiles_catalog_source source{static_cast<uint32_t>(sizeof(source)),
                                                KHAOZ_NATIVE_ABI_VERSION,
                                                format_bytes("source"),
                                                format_bytes(json),
                                                6,
                                                length(json),
                                                static_cast<uint32_t>(file),
                                                0};
        REQUIRE(khaoz_tiles_load_catalog_source(owner.token, ordinal, &source, &info, &error) == KHAOZ_OK);
        if (!error.present) {
            CHECK(info.lineage == read_id);
            CHECK(info.selection == KHAOZ_TILES_BUILDING);
            CHECK(info.binding == 0);
        }
    }

    void denied(khaoz_tiles_admission_reason reason) const {
        REQUIRE(error.present == 1);
        CHECK(error.family == KHAOZ_TILES_FAMILY_ADMISSION);
        CHECK(error.has_reason == 1);
        CHECK(error.reason == reason);
        CHECK(error.detail == 0);
    }

    void finish() {
        REQUIRE(khaoz_tiles_finish_catalog(owner.token, &info, &error) == KHAOZ_OK);
        if (!error.present) {
            CHECK(info.lineage == read_id);
            CHECK(info.selection == KHAOZ_TILES_COMPLETE);
            CHECK(info.binding != 0);
        }
    }

    khaoz_tiles_read_context context() const {
        return {static_cast<uint32_t>(sizeof(khaoz_tiles_read_context)), KHAOZ_NATIVE_ABI_VERSION, read_id,
                info.binding};
    }
};

TEST_CASE("CatalogAttemptsRequireExactOrderAndExplicitFinish" * doctest::test_suite("tiles_format")) {
    catalog_fixture f;
    f.append(0);
    f.denied(KHAOZ_TILES_CATALOG_NOT_BUILDING);
    f.finish();
    f.denied(KHAOZ_TILES_CATALOG_NOT_BUILDING);
    f.begin(2);
    f.append(0);
    REQUIRE_FALSE(f.error.present);
    f.finish();
    f.denied(KHAOZ_TILES_CATALOG_INCOMPLETE);
    SUBCASE("skipped first") {
        f.begin(2);
        f.append(1);
    }
    SUBCASE("repeated first") { f.append(0); }
    SUBCASE("extra") {
        f.append(1);
        REQUIRE_FALSE(f.error.present);
        f.append(2);
    }
    f.denied(KHAOZ_TILES_CATALOG_ORDINAL);
    f.append(1);
    f.denied(KHAOZ_TILES_CATALOG_NOT_BUILDING);
    f.finish();
    f.denied(KHAOZ_TILES_CATALOG_NOT_BUILDING);
    f.begin(0);
    f.finish();
    REQUIRE_FALSE(f.error.present);
    RetainedLease empty;
    f.retain(empty);
    const auto completed = f.context();
    khaoz_tiles_requirement identity{};
    identity.byte_size = static_cast<uint32_t>(sizeof(identity));
    identity.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    identity.operation = KHAOZ_TILES_CATALOG_IDENTITY;
    identity.context = completed;
    khaoz_tiles_admission_result result{};
    REQUIRE(khaoz_tiles_check_admission(empty.token, &identity, &result, &f.error) == KHAOZ_OK);
    CHECK(result.admitted == 1);
    CHECK(result.generation == f.info.generation);
    f.finish();
    f.denied(KHAOZ_TILES_CATALOG_NOT_BUILDING);
    f.append(0);
    f.denied(KHAOZ_TILES_CATALOG_NOT_BUILDING);
    f.begin(1);
    khaoz_tiles_catalog_source invalid{};
    CHECK(khaoz_tiles_load_catalog_source(f.owner.token, 0, &invalid, &f.info, &f.error) ==
          KHAOZ_ERROR_INVALID_ARGUMENT);
    f.append(0);
    f.denied(KHAOZ_TILES_CATALOG_NOT_BUILDING);
    f.begin(0);
    f.finish();
    REQUIRE_FALSE(f.error.present);
    CHECK(f.info.binding != completed.expected_binding);
    khaoz_tiles_catalog_counts sizes{};
    khaoz_tiles_catalog_buffers dst{};
    REQUIRE(khaoz_tiles_copy_catalog(empty.token, &completed, &dst, &sizes, &f.error) ==
            KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    CHECK(sizes.binding == completed.expected_binding);
    CHECK(sizes.materials_required + sizes.archetypes_required == encode_catalog_rows(catalog_data{}).size());
}

TEST_CASE("CatalogLeasesKeepPrefixAndCompleteSelectionsThroughFailureAndRestart" *
          doctest::test_suite("tiles_format")) {
    const RestoreFpEnvironment restore;
    set_upward_with_flush();
    const auto before = observe_fp();
    const auto flags = seed_fp_exceptions();
    RetainedLease none, prefix, pending, completed;
    khaoz_tiles_read_context context{};
    khaoz_tiles_refusal refusal{};
    khaoz_tiles_catalog_buffers buffers{};
    khaoz_tiles_catalog_counts counts{};
    const auto copy = [&](const RetainedLease& held) {
        return khaoz_tiles_copy_catalog(held.token, &context, &buffers, &counts, &refusal);
    };
    const auto denied = [&](const RetainedLease& held, khaoz_tiles_admission_reason reason) {
        for (auto operation : {KHAOZ_TILES_CATALOG, KHAOZ_TILES_CATALOG_IDENTITY}) {
            khaoz_tiles_requirement request{};
            request.byte_size = static_cast<uint32_t>(sizeof(request));
            request.abi_version = KHAOZ_NATIVE_ABI_VERSION;
            request.context = context;
            request.operation = static_cast<uint8_t>(operation);
            khaoz_tiles_admission_result result{};
            REQUIRE(khaoz_tiles_check_admission(held.token, &request, &result, &refusal) == KHAOZ_OK);
            CHECK_FALSE(result.admitted);
            CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
            CHECK(refusal.reason == reason);
        }
        REQUIRE(copy(held) == KHAOZ_OK);
        CHECK(refusal.present == 1);
        CHECK(refusal.reason == reason);
        CHECK(counts.materials_required == 0);
        CHECK(counts.archetypes_required == 0);
    };
    {
        catalog_fixture f;
        f.retain(none);
        context = f.context();
        denied(none, KHAOZ_TILES_CATALOG_UNAVAILABLE);
        constexpr std::string_view a = R"({"materials":[{"id":2,"name":"soil","color":"#123456"}]})";
        constexpr std::string_view b = R"({"archetypes":[{"id":"tree","meshRef":"t","name":"Tree","tags":["oak"]}]})";
        f.begin(2);
        f.append(0, a);
        REQUIRE_FALSE(f.error.present);
        f.retain(prefix);
        denied(prefix, KHAOZ_TILES_CATALOG_UNAVAILABLE);
        f.append(1, b, false);
        REQUIRE_FALSE(f.error.present);
        f.retain(pending);
        denied(pending, KHAOZ_TILES_CATALOG_UNAVAILABLE);
        f.finish();
        REQUIRE_FALSE(f.error.present);
        context = f.context();
        f.retain(completed);
        denied(prefix, KHAOZ_TILES_CATALOG_UNAVAILABLE);
        f.begin(2);
        f.append(0, a);
        f.append(1,
                 R"({"materials":[{"id":4,"name":"ok","color":"#000000"},{"id":2,"name":"dup","color":"#000000"}]})");
        REQUIRE(f.error.reason == KHAOZ_TILES_REASON_CATALOG_MATERIAL_DUPLICATE);
        REQUIRE(f.error.detail != 0);
        CHECK(khaoz_tiles_release_refusal(f.error.detail) == KHAOZ_OK);
        f.error = {};
        f.append(1, b);
        f.denied(KHAOZ_TILES_CATALOG_NOT_BUILDING);
        f.finish();
        f.denied(KHAOZ_TILES_CATALOG_NOT_BUILDING);
        f.begin(1);
        f.append(0, a);
        REQUIRE_FALSE(f.error.present);
        f.finish();
        REQUIRE_FALSE(f.error.present);
        REQUIRE(f.info.binding != context.expected_binding);
        RetainedLease latest;
        f.retain(latest);
        denied(latest, KHAOZ_TILES_WRONG_BINDING);
    }
    denied(prefix, KHAOZ_TILES_CATALOG_UNAVAILABLE);
    denied(pending, KHAOZ_TILES_CATALOG_UNAVAILABLE);
    ++context.expected_lineage;
    denied(completed, KHAOZ_TILES_WRONG_LINEAGE);
    --context.expected_lineage;
    check_copy_aliases(buffers, counts, refusal, [&] { return copy(completed); });
    REQUIRE(copy(completed) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
    REQUIRE(counts.materials_required > 0);
    REQUIRE(counts.archetypes_required > 0);
    std::string rows(size_t{counts.materials_required} + counts.archetypes_required, '?');
    void* data = rows.data();
    auto* bytes = static_cast<uint8_t*>(data);
    buffers = {bytes, bytes + counts.materials_required, counts.materials_required, counts.archetypes_required};
    const auto exact = buffers;
    void* alias = &context;
    const auto binding = context.expected_binding;
    REQUIRE(khaoz_tiles_copy_catalog(completed.token, &context, &buffers,
                                     static_cast<khaoz_tiles_catalog_counts*>(alias),
                                     &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(context.expected_binding == binding);
    for (auto* capacity : {&buffers.material_capacity, &buffers.archetype_capacity}) {
        --*capacity;
        CHECK(copy(completed) == KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        CHECK(counts.materials_required == exact.material_capacity);
        CHECK(counts.archetypes_required == exact.archetype_capacity);
        CHECK(counts.materials_written == 0);
        CHECK(counts.archetypes_written == 0);
        CHECK(rows.find_first_not_of('?') == std::string::npos);
        ++*capacity;
    }
    --buffers.archetypes;
    CHECK(copy(completed) == KHAOZ_ERROR_INVALID_ARGUMENT);
    buffers = exact;
    REQUIRE(copy(completed) == KHAOZ_OK);
    REQUIRE_FALSE(refusal.present);
    CHECK(counts.materials_written == exact.material_capacity);
    CHECK(counts.archetypes_written == exact.archetype_capacity);
    CHECK(counts.lineage == context.expected_lineage);
    CHECK(counts.binding == context.expected_binding);
    trace::row_reader frame(std::as_bytes(std::span(rows)));
    const auto fields = frame.word();
    size_t split = 0;
    for (uint32_t ordinal = 0; ordinal < fields; ++ordinal) {
        const auto offset = rows.size() - frame.remaining().size();
        if (trace::read_field(frame, 0, ordinal).id == 29) {
            split = offset;
            break;
        }
    }
    REQUIRE(split != 0);
    CHECK(counts.materials_written == split);
    trace::row_reader archetypes(std::as_bytes(std::span(buffers.archetypes, counts.archetypes_written)));
    CHECK(archetypes.word() == 29);
    catalog_block decoded;
    REQUIRE(decode_catalog_rows(rows, decoded));
    REQUIRE(decoded.rows().materials.size() == 1);
    REQUIRE(decoded.rows().archetypes.size() == 1);
    CHECK(decoded.rows().materials.front().is_file);
    CHECK_FALSE(decoded.rows().archetypes.front().is_file);
    CHECK(decoded.rows().archetypes.front().tags.has_value());
    check_fp_unchanged(before, flags);
}
} // namespace
