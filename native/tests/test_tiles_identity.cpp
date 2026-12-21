#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_manifest_frame.hpp"
#include "worlddata/store/document_registry.hpp"
#include "worlddata/tiles/byte_codec.hpp"
#include "worlddata/tiles/catalog_rows.hpp"
#include "worlddata/tiles/manifest_rows.hpp"
#include "worlddata/tiles/region_rows.hpp"
#include "worldstore_test_document.hpp"

#include <algorithm>
#include <array>
#include <cfenv>
#include <cstring>
#include <ostream>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;
using namespace khaoz::test;

constexpr auto canonical_a = R"({"rx":0,"rz":0,"planes":[null],"objects":[],"markers":[]})";
constexpr auto canonical_b = R"({"rx":1,"rz":0,"planes":[null],"objects":[],"markers":[]})";
const uint8_t* bytes_of(std::string_view value) {
    const void* data = value.data();
    return static_cast<const uint8_t*>(data);
}
uint32_t byte_count(std::string_view value) { return static_cast<uint32_t>(value.size()); }
std::string hex_hash(std::string_view bytes) { return digest_hex(sha256(std::as_bytes(std::span(bytes)))); }

struct identity_store {
    OwnedWorldDocument doc;
    khaoz_tiles_read_context context{static_cast<uint32_t>(sizeof(context)), KHAOZ_NATIVE_ABI_VERSION, 0, 0};
    khaoz_tiles_publication_info info{};
    khaoz_tiles_refusal refusal{};

    ~identity_store() {
        if (refusal.detail)
            khaoz_tiles_release_refusal(refusal.detail);
    }

    void original(std::string_view raw, bool second = false) {
        std::string json = R"({"formatVersion":1,"id":"w","planeCount":1,"regions":[{"rx":0,"rz":0,"hash":")" +
                           hex_hash(raw) + R"("})";
        if (second)
            json += R"(,{"rx":1,"rz":0,"hash":")" + hex_hash(canonical_b) + R"("})";
        json += "]}";
        khaoz_tiles_manifest_desc desc{static_cast<uint32_t>(sizeof(desc)),
                                       KHAOZ_NATIVE_ABI_VERSION,
                                       bytes_of("world"),
                                       bytes_of(json),
                                       5,
                                       byte_count(json),
                                       KHAOZ_TILES_ORIGINAL,
                                       0};
        REQUIRE(khaoz_tiles_read_manifest(doc.token, &desc, &info, &refusal) == KHAOZ_OK);
        REQUIRE_FALSE(refusal.present);
        context.expected_lineage = info.lineage;
        auto load = [&](int32_t x, std::string_view bytes) {
            khaoz_tiles_region_input input{static_cast<uint32_t>(sizeof(input)),
                                           KHAOZ_NATIVE_ABI_VERSION,
                                           bytes_of("body"),
                                           bytes_of(bytes),
                                           4,
                                           byte_count(bytes),
                                           {x, 0}};
            REQUIRE(khaoz_tiles_read_original_region(doc.token, &input, &info, &refusal) == KHAOZ_OK);
            REQUIRE_FALSE(refusal.present);
        };
        load(0, raw);
        if (second)
            load(1, canonical_b);
    }

    uint64_t retain(RetainedLease& lease) const {
        khaoz_worldstore_lease_info held{};
        REQUIRE(khaoz_worldstore_lease_current(doc.token, &held) == KHAOZ_OK);
        lease.token = held.lease;
        return held.generation;
    }

    uint64_t observed_revision(const RetainedLease& lease, int32_t x) {
        khaoz_tiles_region_counts counts{};
        khaoz_tiles_region_buffers buffers{};
        REQUIRE(khaoz_tiles_read_region(lease.token, {x, 0}, &buffers, &counts, &refusal) ==
                KHAOZ_ERROR_INSUFFICIENT_CAPACITY);
        REQUIRE_FALSE(refusal.present);
        return counts.revision;
    }

    uint32_t attach(const RetainedLease& lease, int32_t x, uint64_t revision, std::string_view text) {
        khaoz_tiles_canonical_desc desc{static_cast<uint32_t>(sizeof(desc)),
                                        KHAOZ_NATIVE_ABI_VERSION,
                                        lease.token,
                                        context.expected_lineage,
                                        {x, 0},
                                        revision,
                                        {static_cast<uint32_t>(sizeof(khaoz_tiles_byte_view)), KHAOZ_NATIVE_ABI_VERSION,
                                         bytes_of(text), byte_count(text), 0}};
        REQUIRE(khaoz_tiles_set_canonical(doc.token, &desc, &refusal) == KHAOZ_OK);
        if (refusal.present) {
            CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
            CHECK(refusal.has_reason == 1);
            CHECK(refusal.rx == x);
            CHECK((refusal.scalar_presence & KHAOZ_TILES_HAS_REGION) != 0);
        }
        return refusal.reason;
    }

    void begin() {
        REQUIRE(khaoz_tiles_begin_catalog(doc.token, 0, &info, &refusal) == KHAOZ_OK);
        REQUIRE_FALSE(refusal.present);
    }

    void finish() {
        REQUIRE(khaoz_tiles_finish_catalog(doc.token, &info, &refusal) == KHAOZ_OK);
        REQUIRE_FALSE(refusal.present);
        context.expected_binding = info.binding;
    }

    std::string read(const RetainedLease& lease, uint32_t kind, std::span<const khaoz_tiles_hash_case> cases = {}) {
        khaoz_tiles_digest256 digest{};
        digest.bytes[0] = 1;
        REQUIRE(khaoz_tiles_read_identity(lease.token, &context, kind, cases.data(),
                                          static_cast<uint32_t>(cases.size()), &digest, &refusal) == KHAOZ_OK);
        if (refusal.present) {
            CHECK(std::ranges::all_of(digest.bytes, [](auto v) { return v == 0; }));
            if (refusal.detail)
                REQUIRE(khaoz_tiles_release_refusal(std::exchange(refusal.detail, 0)) == KHAOZ_OK);
            return {};
        }
        return trace::field_bits(std::as_bytes(std::span(digest.bytes)));
    }
};

template <class T> T* shared_storage(void* storage) { return static_cast<T*>(storage); }

TEST_CASE("IdentityOutputsNeverOverwriteBorrowedInputs" * doctest::test_suite("tiles_identity")) {
    identity_store store;
    khaoz_tiles_canonical_desc desc{};
    desc.byte_size = static_cast<uint32_t>(sizeof(desc));
    desc.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    desc.canonical = {static_cast<uint32_t>(sizeof(desc.canonical)), KHAOZ_NATIVE_ABI_VERSION,
                      shared_storage<const uint8_t>(&store.refusal), 1, 0};
    store.context.expected_lineage = 37;
    store.refusal.present = 81;
    CHECK(khaoz_tiles_set_canonical(store.doc.token, &desc, &store.refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(store.refusal.present == 81);
    CHECK(khaoz_tiles_set_canonical(store.doc.token, &desc, shared_storage<khaoz_tiles_refusal>(&desc)) ==
          KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(desc.byte_size == sizeof(desc));
    alignas(8) khaoz_tiles_digest256 digest{};
    uint16_t unit = '1';
    khaoz_tiles_hash_case row{{5, 0}, &unit, &unit, 1, 1};
    auto read = [&](khaoz_tiles_digest256* result) {
        return khaoz_tiles_read_identity(0, &store.context, 1, &row, 1, result, &store.refusal);
    };
    digest.bytes[0] = 52;
    row.lower = shared_storage<const uint16_t>(&digest);
    CHECK(read(&digest) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(digest.bytes[0] == 52);
    CHECK(store.refusal.present == 0);
    row.lower = &unit;
    row.raw = shared_storage<const uint16_t>(&store.refusal);
    store.refusal.present = 17;
    CHECK(read(&digest) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(store.refusal.present == 17);
    CHECK(digest.bytes[0] == 0);
    row.raw = &unit;
    CHECK(read(shared_storage<khaoz_tiles_digest256>(&row)) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(row.key.rx == 5);
    CHECK(read(shared_storage<khaoz_tiles_digest256>(&store.context)) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(store.context.expected_lineage == 37);
    store.refusal.present = 91;
    CHECK(read(shared_storage<khaoz_tiles_digest256>(&store.refusal)) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(store.refusal.present == 91);
}

TEST_CASE("CanonicalPairsRequireSameOwnerBodyAndDecodedContent" * doctest::test_suite("tiles_identity")) {
    identity_store a, foreign;
    a.original(canonical_a, true);
    foreign.original(canonical_a, true);
    RetainedLease before, other, after;
    const RestoreFpEnvironment restore;
    set_upward_with_flush();
    const auto hostile = observe_fp();
    const int flags = seed_fp_exceptions();
    auto gen = a.retain(before);
    REQUIRE(foreign.retain(other) == gen);
    auto first = a.observed_revision(before, 0);
    auto second = a.observed_revision(before, 1);
    REQUIRE(first < gen);
    REQUIRE(a.read(before, 1).empty());
    CHECK(a.refusal.reason == KHAOZ_TILES_MISSING_CANONICAL);
    CHECK(a.attach(other, 0, first, canonical_a) == KHAOZ_TILES_WRONG_LINEAGE);
    CHECK(a.attach(before, 0, gen, canonical_a) == KHAOZ_TILES_STALE_BASE);
    CHECK(a.attach(before, 0, first, canonical_b) == KHAOZ_TILES_CANONICAL_MISMATCH);
    CHECK(a.attach(before, 0, first, R"({"planes":[null],"objects":[{"id":1}]})") == KHAOZ_TILES_CANONICAL_MISMATCH);
    RetainedLease unchanged;
    REQUIRE(a.retain(unchanged) == gen);
    CHECK(a.attach(before, 0, first, {}) == KHAOZ_TILES_MISSING_CANONICAL);
    REQUIRE(a.attach(before, 0, first, canonical_a) == 0);
    REQUIRE(a.attach(before, 1, second, canonical_b) == 0);
    REQUIRE(a.retain(after) == gen + 2);
    CHECK_FALSE(a.read(after, 1).empty());
    CHECK(a.read(before, 1).empty());
    CHECK(std::fetestexcept(FE_ALL_EXCEPT) == flags);
    const auto restored = observe_fp();
    CHECK(hostile.rounding == restored.rounding);
    CHECK(hostile.midpoint == restored.midpoint);
    CHECK(hostile.subnormal_input == restored.subnormal_input);
    CHECK(hostile.subnormal_output == restored.subnormal_output);
}

TEST_CASE("CanonicalComparisonPreservesTiesTagsAndOrdinalMarkerOrder" * doctest::test_suite("tiles_identity")) {
    identity_store store;
    store.original(R"({"planes":[null],"objects":[{"id":7,"rotation":5,"tags":["z",null]},{"id":7,"tags":[]}],)"
                   R"("markers":[{"name":"\ue000"},{"name":"\ud800\udc00"}]})");
    RetainedLease held;
    auto generation = store.retain(held);
    const std::string canonical = R"({"planes":[null],"objects":[{"id":7,"rotation":1,"tags":["z",null]},{"id":7}],)"
                                  R"("markers":[{"name":"\ud800\udc00"},{"name":"\ue000"}]})";
    auto changed = canonical;
    changed.at(changed.find('z')) = 'a';
    CHECK(store.attach(held, 0, generation, changed) == KHAOZ_TILES_CANONICAL_MISMATCH);
    constexpr auto swapped = R"({"planes":[null],"objects":[{"id":7},{"id":7,"rotation":1,"tags":["z",null]}],)"
                             R"("markers":[{"name":"\ud800\udc00"},{"name":"\ue000"}]})";
    CHECK(store.attach(held, 0, generation, swapped) == KHAOZ_TILES_CANONICAL_MISMATCH);
    CHECK(store.attach(held, 0, generation, canonical) == 0);
}

TEST_CASE("CompletedEmptySelectionDoesNotAdmitHeldPrefixOrAnotherBinding" * doctest::test_suite("tiles_identity")) {
    identity_store store;
    store.original(canonical_a);
    RetainedLease none, prefix, first, second;
    store.retain(none);
    store.begin();
    store.retain(prefix);
    store.finish();
    store.retain(first);
    auto binding = store.context.expected_binding;
    CHECK(store.read(none, 2).empty());
    CHECK(store.refusal.reason == KHAOZ_TILES_CATALOG_UNAVAILABLE);
    CHECK(store.read(prefix, 2).empty());
    CHECK(store.refusal.reason == KHAOZ_TILES_CATALOG_UNAVAILABLE);
    const auto digest = store.read(first, 2);
    REQUIRE_FALSE(digest.empty());
    store.begin();
    store.finish();
    store.retain(second);
    CHECK(store.read(second, 2) == digest);
    store.context.expected_binding = binding;
    CHECK(store.read(second, 2).empty());
    CHECK(store.refusal.reason == KHAOZ_TILES_WRONG_BINDING);
    REQUIRE(khaoz_worldstore_destroy_document(std::exchange(store.doc.token, 0)) == KHAOZ_OK);
    CHECK(store.read(first, 2) == digest);
}

std::string check_success(identity_store& store, const RetainedLease& held, const trace::frame& frame,
                          std::optional<float> yaw, std::string_view lower,
                          std::span<const khaoz_tiles_hash_case> pairs = {}) {
    trace::manifest_frame actual;
    actual.number(1, trace::field_type::f32, yaw);
    actual.text(2, lower);
    actual.digest(3, store.read(held, 1, pairs));
    actual.digest(4, store.read(held, 2));
    actual.digest(5, store.read(held, 3, pairs));
    const auto bytes = actual.encode(frame.step);
    trace::compare_frame(frame, bytes);
    return bytes;
}

std::string check_live_identity(identity_store& store, const trace::frame& frame, std::string_view payload) {
    manifest header;
    header.format_version = 1;
    header.plane_count = 1;
    const bool missing = frame.step == 8007;
    auto& regions = header.regions.emplace();
    regions.push_back(manifest_region{-1, 0, std::string("AbC")});
    regions.push_back(manifest_region{
        3, -1, missing ? nullable_manifest_text{} : nullable_manifest_text(u"A\u00c9\U00010400-not-hex")});
    auto rows = encode_manifest_rows(header);
    catalog_data data;
    for (auto name : {"A", "B", "C"}) {
        auto& a = data.archetypes.emplace_back();
        a.key = std::string(name);
        a.name = a.key;
        a.id = name[0] == 'A' ? u"\ue000" : u"\U00010000";
        a.mesh_ref = std::string("m");
    }
    data.archetypes[2].lod_mesh_ref = std::string{};
    if (!missing) {
        REQUIRE(payload.size() == 4);
        std::memcpy(&data.archetypes[1].yaw_offset_degrees, payload.data(), 4);
    }
    auto catalog_rows = encode_catalog_rows(data);
    khaoz_tiles_patch_desc patch{};
    patch.byte_size = static_cast<uint32_t>(sizeof(patch));
    patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    patch.tag = KHAOZ_TILES_TRUSTED_LIVE;
    patch.catalog_action = KHAOZ_TILES_UPSERT;
    patch.catalog_covered = patch.all_residents = patch.has_order_cause = 1;
    patch.header = bytes_of(rows);
    patch.header_bytes = byte_count(rows);
    patch.catalog = bytes_of(catalog_rows);
    patch.catalog_bytes = byte_count(catalog_rows);
    REQUIRE(khaoz_tiles_apply_patch(store.doc.token, &patch, &store.info, &store.refusal) == KHAOZ_OK);
    REQUIRE_FALSE(store.refusal.present);
    store.context.expected_lineage = store.info.lineage;
    store.context.expected_binding = store.info.binding;
    RetainedLease held;
    store.retain(held);
    if (missing) {
        REQUIRE(store.read(held, 1).empty());
        CHECK(store.refusal.family == KHAOZ_TILES_FAMILY_WORLD);
        CHECK(store.refusal.reason == KHAOZ_TILES_REASON_MANIFEST_REGION_HASH_MISSING);
        CHECK(store.refusal.rx == 3);
        CHECK(store.refusal.rz == -1);
        trace::manifest_frame actual;
        actual.number(6, trace::field_type::u32, std::optional(store.refusal.reason));
        actual.signed_word(7, store.refusal.rx);
        actual.signed_word(8, store.refusal.rz);
        auto bytes = actual.encode(frame.step);
        trace::compare_frame(frame, bytes);
        return bytes;
    }
    std::shared_ptr<const version> snapshot;
    REQUIRE(acquire_leased_version(held.token, snapshot) == KHAOZ_OK);
    const auto* selection = catalog(*snapshot);
    REQUIRE(selection != nullptr);
    const auto& effective = selection->rows();
    const auto& yaw = effective.archetypes.at(effective.archetype_index.at(u"B")).yaw_offset_degrees;
    const std::string lower_text = "a\xc3\xa9\xf0\x90\x90\xa8-not-hex";
    auto lower = required_row(ordinal_key(lower_text));
    std::u16string raw = u"A\u00c9\U00010400-not-hex";
    std::vector<uint16_t> units(raw.begin(), raw.end()), folded(lower.begin(), lower.end());
    std::array<uint16_t, 3> abc{'A', 'b', 'C'}, small{'a', 'b', 'c'};
    std::array<khaoz_tiles_hash_case, 2> pairs{
        {{{-1, 0}, abc.data(), small.data(), 3, 1},
         {{3, -1}, units.data(), folded.data(), static_cast<uint32_t>(units.size()), 1}}};
    REQUIRE(units.size() == folded.size());
    auto bytes = check_success(store, held, frame, yaw, lower_text, pairs);
    if (frame.step != 8002)
        return bytes;
    const auto saved = pairs[0];
    pairs[0] = pairs[1];
    CHECK(store.read(held, 1, pairs).empty());
    CHECK(store.refusal.reason == KHAOZ_TILES_HASH_CASE_MISMATCH);
    pairs[0] = saved;
    pairs[0].raw = small.data();
    CHECK(store.read(held, 1, pairs).empty());
    CHECK(store.refusal.reason == KHAOZ_TILES_HASH_CASE_MISMATCH);
    CHECK(store.read(held, 1).empty());
    CHECK(store.refusal.reason == KHAOZ_TILES_HASH_CASE_MISMATCH);
    pairs[0] = {{-1, 0}, nullptr, nullptr, 0, 0};
    CHECK(store.read(held, 1, pairs).empty());
    CHECK(store.refusal.reason == KHAOZ_TILES_HASH_CASE_MISMATCH);
    CHECK(store.refusal.rx == -1);
    return bytes;
}

TEST_CASE("SchemeTwoMatchesFrozenIdentityRows" * doctest::test_suite("tiles_identity")) {
    std::ifstream stream("fixtures/tiles/inventory.json", std::ios::binary);
    REQUIRE(stream.is_open());
    const std::string inventory{std::istreambuf_iterator<char>(stream), std::istreambuf_iterator<char>()};
    const auto get = [](json::node object, std::string_view name) {
        return object.find(name, json::duplicate_policy::refuse, json::name_matching::exact).value;
    };
    uint32_t next = 8001;
    REQUIRE(json::reader::read(inventory, [&](const khaoz::fp::FpScope&, json::node root) {
        get(root, "common").for_each_element([&](size_t, json::node entry) {
            if (get(entry, "opcode").number_text() != "9")
                return;
            REQUIRE(get(entry, "step").number_text() == std::to_string(next));
            const auto sides = get(entry, "executingSides");
            REQUIRE(sides.size() == 2);
            sides.for_each_element([](size_t ordinal, json::node side) {
                CHECK(side.string() == (ordinal == 0 ? "managed" : "native-identity"));
            });
            const auto input = trace::unhex(get(entry, "input").string());
            const auto expected = trace::unhex(get(entry, "expected").string());
            trace::row_reader reader(std::as_bytes(std::span(expected)));
            auto frame = trace::read_frame(reader);
            CAPTURE(frame.step);
            REQUIRE(frame.step == next++);
            REQUIRE(reader.remaining().empty());
            trace::replay_identity(frame, input);
        });
    }));
    CHECK(next == 8008);
}
} // namespace

namespace khaoz::worlddata::tiles::trace {
std::string replay_identity(const frame& row, std::string_view input) {
    identity_store store;
    if (row.step != 8001)
        return check_live_identity(store, row, input);
    store.original(input);
    RetainedLease original, held;
    const auto revision = store.retain(original);
    REQUIRE(store.attach(original, 0, revision, canonical_a) == 0);
    store.begin();
    store.finish();
    store.retain(held);
    return check_success(store, held, row, std::nullopt, hex_hash(canonical_a));
}
} // namespace khaoz::worlddata::tiles::trace
