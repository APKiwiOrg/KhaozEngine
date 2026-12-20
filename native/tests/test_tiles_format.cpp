#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "tiles_manifest_frame.hpp"
#include "worlddata/tiles/byte_codec.hpp"
#include "worlddata/tiles/manifest_rows.hpp"
#include "worlddata/tiles/region_rows.hpp"
#include "worldstore_test_document.hpp"

#include <algorithm>
#include <array>
#include <cfenv>
#include <cstring>
#include <ostream>
#include <type_traits>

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
        CHECK(info.lineage == owner.token);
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
        CHECK(info.selection == KHAOZ_TILES_NONE);
    }

    uint64_t retain(RetainedLease& lease) const {
        khaoz_worldstore_lease_info held{};
        REQUIRE(khaoz_worldstore_lease_current(owner.token, &held) == KHAOZ_OK);
        lease.token = held.lease;
        return held.generation;
    }
};

TEST_CASE("PatchAndManifestRequireDisjointPublicationOutputs" * doctest::test_suite("tiles_format")) {
    OwnedWorldDocument doc;
    const auto verify = [&](auto submit) {
        khaoz_tiles_publication_info info{};
        khaoz_tiles_refusal error{};
        info.lineage = doc.token;
        CHECK(submit(&info, nullptr) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(info.lineage == 0);
        error.present = 1;
        CHECK(submit(nullptr, &error) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(error.present == 0);

        REQUIRE(submit(&info, &error) == KHAOZ_OK);
        CHECK(info.lineage == doc.token);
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
    SUBCASE("patch") {
        khaoz_tiles_patch_desc patch{};
        patch.byte_size = static_cast<uint32_t>(sizeof(patch));
        patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        patch.lineage = doc.token;
        patch.tag = KHAOZ_TILES_TRUSTED_LIVE;
        verify_input(patch, [&](auto desc, auto info, auto error) {
            return khaoz_tiles_apply_patch(doc.token, desc, info, error);
        });
        verify([&](auto info, auto error) { return khaoz_tiles_apply_patch(doc.token, &patch, info, error); });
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
    REQUIRE(json::reader::read(inventory, [&](const khaoz::fp::FpScope&, json::node root) {
        get(root, "pending").for_each_element([&](size_t, json::node entry) {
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
                CHECK(counts.lineage == file.owner.token);
                CHECK(counts.loaded_written == 3);
                CHECK(std::ranges::count(flags, 0) == 3);
                CHECK(std::string(rows.begin(), rows.end()) == expected);
            } else {
                trace::row_reader reader(std::as_bytes(std::span(input)));
                const auto size = reader.block().size();
                file.start(std::string_view(input).substr(4, size));
                const auto body = std::string_view(input).substr(4 + size);
                file.load(body, -1);
                file.retain(lease);
                khaoz_tiles_region_counts counts{};
                khaoz_tiles_region_buffers buffer{};
                const auto copy = [&] {
                    return khaoz_tiles_read_region(lease.token, {-1, 0}, &buffer, &counts, &file.error);
                };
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
    }));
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
    CHECK(std::fetestexcept(FE_ALL_EXCEPT) == flags);
    const auto after = observe_fp();
    CHECK(before.rounding == after.rounding);
    CHECK(before.midpoint == after.midpoint);
    CHECK(before.subnormal_input == after.subnormal_input);
    CHECK(before.subnormal_output == after.subnormal_output);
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
        region_block partial;
        partial.coord.rx = -1;
        partial.planes.emplace_back().coverage = 1;
        partial.objects_covered = partial.markers_covered = false;
        const auto encoded = encode_region_rows(partial);
        khaoz_tiles_patch_region row{};
        row.rx = -1;
        row.action = KHAOZ_TILES_UPSERT;
        row.rows = format_bytes(encoded);
        row.row_bytes = length(encoded);
        khaoz_tiles_patch_desc patch{};
        patch.byte_size = static_cast<uint32_t>(sizeof(patch));
        patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        patch.lineage = lineage;
        patch.expected_base = file.info.generation;
        patch.regions = &row;
        patch.region_count = 1;
        patch.tag = KHAOZ_TILES_TRUSTED_LIVE;
        REQUIRE(khaoz_tiles_apply_patch(lineage, &patch, &file.info, &file.error) == KHAOZ_OK);
        REQUIRE(file.error.present == 0);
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
} // namespace
