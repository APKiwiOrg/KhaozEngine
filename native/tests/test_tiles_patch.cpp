#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_handover_fixture.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_patch_fixture.hpp"
#include "tiles_region_draft.hpp"
#include "worlddata/tiles/catalog_rows.hpp"
#include "worlddata/tiles/manifest_rows.hpp"
#include "worlddata/tiles/patch.hpp"
#include "worlddata/tiles/region_rows.hpp"
#include "worldstore_test_document.hpp"

#include <algorithm>
#include <array>
#include <cstring>
#include <ostream>

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

const uint8_t* data_of(const std::string& bytes) {
    const void* data = bytes.data();
    return static_cast<const uint8_t*>(data);
}

struct patch_fixture {
    std::unique_ptr<document> owner = std::make_unique<document>();
    std::string header = encode_manifest_rows([] {
        manifest m;
        m.format_version = 1;
        m.plane_count = 1;
        return m;
    }());
    std::string selection = encode_catalog_rows(catalog_data{});
    std::array<std::string, 2> encoded, canonical;
    std::array<khaoz_tiles_patch_region, 2> rows{};
    khaoz_tiles_patch_desc desc{};
    khaoz_tiles_publication_info info{};
    refusal_detail error;

    patch_fixture() {
        desc.byte_size = static_cast<uint32_t>(sizeof(desc));
        desc.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        desc.tag = KHAOZ_TILES_TRUSTED_LIVE;
        residents(true);
        desc.header = data_of(header);
        desc.header_bytes = static_cast<uint32_t>(header.size());
        desc.regions = rows.data();
        desc.region_count = 2;
        body<0>(1);
        body<1>(7);
    }

    void residents(bool all, uint8_t cause = KHAOZ_WORLDSTORE_EDIT) {
        desc.all_residents = desc.has_order_cause = all ? 1 : 0;
        desc.order_cause = all ? cause : 0;
    }

    template <uint32_t index> void body(int16_t height, bool complete = true) {
        khaoz::test::region_draft value;
        value.coord.rx = static_cast<int32_t>(index);
        auto& plane = value.planes.emplace_back();
        plane.coverage = complete ? region_plane::full : 1;
        plane.heights.emplace(1, height);
        const std::array bytes{static_cast<std::byte>(height), std::byte{0}};
        canonical[index] = R"({"rx":)" + std::to_string(index) + R"(,"rz":0,"planes":[{"heights":")" +
                           encode_base64(bytes) + R"("}],"objects":[],"markers":[]})";
        value.markers_covered = value.objects_covered = complete;
        encoded[index] = encode_region_rows(khaoz::test::store_region(value));
        auto& row = rows[index];
        row.rx = value.coord.rx;
        row.rows = data_of(encoded[index]);
        row.row_bytes = static_cast<uint32_t>(encoded[index].size());
        row.ordinal = index;
        row.action = KHAOZ_TILES_UPSERT;
        row.canonical = complete ? data_of(canonical[index]) : nullptr;
        row.canonical_bytes = complete ? static_cast<uint32_t>(canonical[index].size()) : 0;
    }

    khaoz_status apply(uint8_t action = KHAOZ_TILES_REMOVE) {
        desc.expected_base = owner->lease_current()->generation();
        desc.catalog_action = action;
        desc.catalog_covered = 1;
        desc.catalog = action == KHAOZ_TILES_UPSERT ? data_of(selection) : nullptr;
        desc.catalog_bytes = action == KHAOZ_TILES_UPSERT ? static_cast<uint32_t>(selection.size()) : 0;
        const khaoz::fp::FpScope scope;
        const auto status = apply_patch(*owner, scope, {45, desc, info}, error);
        if (status == KHAOZ_OK && !error.admission_reason) {
            desc.lineage = info.lineage;
            desc.prior_binding = info.binding;
        }
        return status;
    }
};

khaoz_tiles_requirement request(khaoz_tiles_operation operation, uint64_t binding = 0) {
    khaoz_tiles_requirement req{};
    req.context.expected_lineage = 45;
    req.context.expected_binding = binding;
    req.rx = 1;
    req.operation = static_cast<uint8_t>(operation);
    req.layers = operation == KHAOZ_TILES_FIELDS ? 1 : 0;
    return req;
}

} // namespace

namespace khaoz::worlddata::tiles::trace {
std::vector<std::string> replay_scope() {
    patch_fixture fixture;
    std::vector<std::string> frames;
    const auto record = [&](const version& snapshot, khaoz_tiles_operation operation, khaoz_status status = KHAOZ_OK,
                            std::optional<khaoz_tiles_admission_reason> denied = {}) {
        const auto check = admit(snapshot, request(operation));
        trace::manifest_frame frame;
        frame.number(1, trace::field_type::u64, std::optional(snapshot.generation()));
        frame.present_row(2, catalog(snapshot) != nullptr);
        frame.number(3, trace::field_type::u32, std::optional(static_cast<uint32_t>(status)));
        std::optional<uint32_t> reason;
        if (denied)
            reason = *denied;
        else if (check.reason)
            reason = *check.reason;
        frame.number(4, trace::field_type::u32, reason);
        std::optional<int32_t> height;
        if (!reason && status == KHAOZ_OK) {
            const auto* region = find_region(snapshot, {1, 0});
            REQUIRE(region != nullptr);
            height = required_row(region->planes.at(0).heights).at(0);
        }
        frame.signed_word(5, height);
        frames.push_back(frame.encode(9001 + static_cast<uint32_t>(frames.size())));
    };
    REQUIRE(fixture.apply(KHAOZ_TILES_UPSERT) == KHAOZ_OK);
    auto first = fixture.owner->lease_current();
    auto binding = fixture.info.binding;
    CHECK(binding != 0);
    CHECK_FALSE(admit(*first, request(KHAOZ_TILES_WORLD_IDENTITY)).reason.has_value());
    record(*first, KHAOZ_TILES_WORLD_IDENTITY);
    fixture.body<1>(37);
    fixture.residents(false);
    fixture.desc.region_count = 1;
    REQUIRE(fixture.apply(KHAOZ_TILES_KEEP) == KHAOZ_OK);
    auto scoped = fixture.owner->lease_current();
    CHECK(admit(*scoped, request(KHAOZ_TILES_WORLD_IDENTITY)).reason == KHAOZ_TILES_INCOMPLETE_SCOPE);
    CHECK(admit(*scoped, request(KHAOZ_TILES_FIELDS)).reason == KHAOZ_TILES_INCOMPLETE_SCOPE);
    const auto changed = diff(*first, *scoped);
    REQUIRE(changed.size() == 1);
    CHECK(changed.front().key == tile_key(admission_kind));
    record(*scoped, KHAOZ_TILES_WORLD_IDENTITY);
    record(*first, KHAOZ_TILES_WORLD_IDENTITY);
    fixture.residents(true);
    fixture.desc.region_count = 2;
    REQUIRE(fixture.apply(KHAOZ_TILES_KEEP) == KHAOZ_OK);
    record(*fixture.owner->lease_current(), KHAOZ_TILES_WORLD_IDENTITY);
    REQUIRE(fixture.apply(KHAOZ_TILES_KEEP) == KHAOZ_OK);
    record(*fixture.owner->lease_current(), KHAOZ_TILES_WORLD_IDENTITY);
    REQUIRE(fixture.apply(KHAOZ_TILES_UPSERT) == KHAOZ_OK);
    auto replacement = fixture.owner->lease_current();
    CHECK(fixture.info.binding != binding);
    CHECK(admit(*replacement, request(KHAOZ_TILES_CATALOG, binding)).reason == KHAOZ_TILES_WRONG_BINDING);
    CHECK_FALSE(admit(*first, request(KHAOZ_TILES_CATALOG, binding)).reason.has_value());
    record(*replacement, KHAOZ_TILES_WORLD_IDENTITY);
    REQUIRE(fixture.apply() == KHAOZ_OK);
    auto cleared = fixture.owner->lease_current();
    CHECK(admit(*cleared, request(KHAOZ_TILES_CATALOG)).reason == KHAOZ_TILES_CATALOG_UNAVAILABLE);
    record(*cleared, KHAOZ_TILES_WORLD_IDENTITY);
    fixture.desc.lineage = 46;
    REQUIRE(fixture.apply() == KHAOZ_OK);
    record(*fixture.owner->lease_current(), KHAOZ_TILES_WORLD_IDENTITY, KHAOZ_OK,
           required_row(fixture.error.admission_reason));
    fixture.desc.lineage = 45;
    fixture.rows[1].ordinal = 0;
    const auto bad_order = fixture.apply();
    record(*fixture.owner->lease_current(), KHAOZ_TILES_WORLD_IDENTITY, bad_order);
    fixture.body<0>(9);
    fixture.rows[1].ordinal = 1;
    --fixture.rows[1].row_bytes;
    const auto bad_last = fixture.apply();
    record(*fixture.owner->lease_current(), KHAOZ_TILES_WORLD_IDENTITY, bad_last);
    record(*fixture.owner->lease_current(), KHAOZ_TILES_WORLD_IDENTITY);
    fixture.body<0>(1);
    fixture.body<1>(37, false);
    REQUIRE(fixture.apply() == KHAOZ_OK);
    auto partial = fixture.owner->lease_current();
    CHECK(find_region(*partial, {0, 0}) == find_region(*cleared, {0, 0}));
    CHECK_FALSE(admit(*partial, request(KHAOZ_TILES_FIELDS)).reason.has_value());
    CHECK_FALSE(admit(*partial, request(KHAOZ_TILES_FIELDS)).value.canonical_valid);
    CHECK(partial->find(tile_key(canonical_kind, {1, 0})) == nullptr);
    record(*partial, KHAOZ_TILES_FIELDS);
    record(*partial, KHAOZ_TILES_REGION);
    record(*partial, KHAOZ_TILES_WORLD_IDENTITY);
    fixture.owner.reset();
    record(*first, KHAOZ_TILES_WORLD_IDENTITY);
    return frames;
}
} // namespace khaoz::worlddata::tiles::trace

namespace {
TEST_CASE("AtomicCoverageAndSelectionMatchPublicationContract" * doctest::test_suite("tiles_patch")) {
    const auto frames = trace::replay_scope();
    REQUIRE(frames.size() == 15);
    std::ifstream file("fixtures/tiles/inventory.json", std::ios::binary);
    REQUIRE(file.is_open());
    const std::string inventory{std::istreambuf_iterator<char>(file), std::istreambuf_iterator<char>()};
    const auto get = [](json::node n, std::string_view key) {
        return n.find(key, json::duplicate_policy::refuse, json::name_matching::exact).value;
    };
    REQUIRE(json::reader::read(inventory, [&](const khaoz::fp::FpScope&, json::node root) {
        size_t i = 0;
        get(root, "pending").for_each_element([&](size_t, json::node entry) {
            if (get(entry, "opcode").number_text() != "10")
                return;
            CAPTURE(i);
            REQUIRE(get(entry, "step").number_text() == std::to_string(9001 + i));
            CHECK(trace::unhex(get(entry, "input").string()) == std::string(1, static_cast<char>(i + 1)));
            CHECK(frames.at(i) == trace::unhex(get(entry, "expected").string()));
            ++i;
        });
        CHECK(i == 15);
    }));
}

manifest with_unloaded_b() {
    manifest m;
    m.format_version = 1;
    m.plane_count = 1;
    m.regions.emplace().emplace_back(manifest_region{1, 0, std::nullopt});
    return m;
}

TEST_CASE("ACanonicalRowAfterAnAbandonedVersionNamesTheGenerationOfItsBody" * doctest::test_suite("tiles_patch")) {
    patch_fixture fixture;
    REQUIRE(fixture.apply(KHAOZ_TILES_UPSERT) == KHAOZ_OK);
    (void)fixture.owner->prepare();
    fixture.owner->abandon();
    fixture.body<1>(9);
    REQUIRE(fixture.apply(KHAOZ_TILES_KEEP) == KHAOZ_OK);
    REQUIRE_FALSE(fixture.error.admission_reason.has_value());

    const auto head = fixture.owner->lease_current();
    const auto* body = find_region(*head, {1, 0});
    REQUIRE(body != nullptr);
    const auto* canonical =
        dynamic_cast<const tile_block<canonical_content>*>(head->find(tile_key(canonical_kind, {1, 0})));
    REQUIRE(canonical != nullptr);
    CHECK(body->generation() == head->generation());
    CHECK(canonical->value.revision == body->generation());
}

TEST_CASE("ContradictoryLiveMembershipRefusesTheCoordinateWithoutPublication" * doctest::test_suite("tiles_patch")) {
    khaoz::test::OwnedWorldDocument doc;
    patch_fixture f;
    auto& d = f.desc;
    khaoz_tiles_refusal refusal{};
    REQUIRE(khaoz_tiles_apply_patch(doc.token, &d, &f.info, &refusal) == KHAOZ_OK);
    REQUIRE(refusal.present == 0);
    const auto base = f.info.generation;
    d.lineage = f.info.lineage;
    d.expected_base = base;
    const auto unloaded = encode_manifest_rows(with_unloaded_b());
    auto& b = f.rows[1];
    SUBCASE("source removal without a header") {
        f.residents(false);
        d.header = nullptr;
        d.header_bytes = 0;
        b = {};
        b.rx = 1;
        b.source_action = KHAOZ_TILES_REMOVE;
    }
    SUBCASE("source removal with a retained resident") {
        f.residents(false);
        b = {};
        b.rx = 1;
        b.source_action = KHAOZ_TILES_REMOVE;
    }
    SUBCASE("unloaded header entry overlaps a resident upsert") {
        d.header = data_of(unloaded);
        d.header_bytes = static_cast<uint32_t>(unloaded.size());
    }
    SUBCASE("unloaded header entry overlaps an omitted resident") {
        f.residents(false);
        d.region_count = 1;
        d.header = data_of(unloaded);
        d.header_bytes = static_cast<uint32_t>(unloaded.size());
    }
    REQUIRE(khaoz_tiles_apply_patch(doc.token, &d, &f.info, &refusal) == KHAOZ_OK);
    CHECK(refusal.present == 1);
    CHECK(refusal.family == KHAOZ_TILES_FAMILY_ADMISSION);
    CHECK(refusal.has_reason == 1);
    CHECK(refusal.reason == KHAOZ_TILES_INCOMPLETE_SCOPE);
    CHECK(refusal.scalar_presence == KHAOZ_TILES_HAS_REGION);
    CHECK(refusal.rx == 1);
    CHECK(refusal.rz == 0);
    CHECK(f.info.generation == 0);
    khaoz::test::RetainedLease lease;
    khaoz_worldstore_lease_info head{};
    REQUIRE(khaoz_worldstore_lease_current(doc.token, &head) == KHAOZ_OK);
    lease.token = head.lease;
    CHECK(head.generation == base);
    auto req = request(KHAOZ_TILES_MEMBERSHIP);
    req.byte_size = static_cast<uint32_t>(sizeof(req));
    req.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    req.context = {static_cast<uint32_t>(sizeof(req.context)), KHAOZ_NATIVE_ABI_VERSION, d.lineage, 0};
    khaoz_tiles_admission_result result{};
    REQUIRE(khaoz_tiles_check_admission(lease.token, &req, &result, &refusal) == KHAOZ_OK);
    CHECK(result.admitted == 1);
    CHECK(result.membership == KHAOZ_TILES_RESIDENT);
}

TEST_CASE("ResidencyRemovalAndUnloadedDeletePreserveCausesAndRevisions" * doctest::test_suite("tiles_patch")) {
    patch_fixture f;
    REQUIRE(f.apply() == KHAOZ_OK);
    auto loaded = f.owner->lease_current();
    const auto* initial = find_region(*loaded, {1, 0});
    REQUIRE(initial);
    auto m = with_unloaded_b();
    auto expected_manifest_cause = change_cause::residency;
    SUBCASE("residency only") {}
    SUBCASE("rename and unload") {
        m.display_name = std::string{"renamed"};
        expected_manifest_cause = change_cause::edit;
    }
    const auto unloaded_header = encode_manifest_rows(m);
    f.desc.header = data_of(unloaded_header);
    f.desc.header_bytes = static_cast<uint32_t>(unloaded_header.size());
    auto& b = f.rows[1];
    b = {};
    b.rx = 1;
    b.action = KHAOZ_TILES_REMOVE;
    b.source_action = KHAOZ_TILES_UPSERT;
    b.cause = KHAOZ_WORLDSTORE_RESIDENCY;
    f.residents(true, KHAOZ_WORLDSTORE_RESIDENCY);
    REQUIRE(f.apply() == KHAOZ_OK);
    f.residents(true);
    auto unloaded = f.owner->lease_current();
    const auto membership = request(KHAOZ_TILES_MEMBERSHIP);
    CHECK(admit(*unloaded, membership).value.membership == KHAOZ_TILES_UNLOADED);
    CHECK_FALSE(find_region(*unloaded, {1, 0}));
    const auto changes = diff(*loaded, *unloaded);
    const auto changed = [&](block_key key, change_kind kind, change_cause cause = change_cause::residency) {
        auto it = std::ranges::find(changes, key, &change_entry::key);
        REQUIRE(it != changes.end());
        CHECK(it->kind == kind);
        CHECK(it->cause == cause);
        CHECK(it->generation == unloaded->generation());
    };
    changed(tile_key(region_kind, {1, 0}), change_kind::removed);
    changed(tile_key(canonical_kind, {1, 0}), change_kind::removed);
    changed(tile_key(order_kind), change_kind::changed);
    changed(tile_key(manifest_kind), change_kind::changed, expected_manifest_cause);
    changed(tile_key(source_kind, {1, 0}), change_kind::added);
    f.desc.header = data_of(f.header);
    f.desc.header_bytes = static_cast<uint32_t>(f.header.size());
    f.desc.region_count = 1;
    CHECK(f.apply() == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(f.owner->lease_current()->generation() == unloaded->generation());
    f.desc.region_count = 2;
    b.action = KHAOZ_TILES_KEEP;
    b.source_action = KHAOZ_TILES_REMOVE;
    b.cause = KHAOZ_WORLDSTORE_EDIT;
    REQUIRE(f.apply() == KHAOZ_OK);
    auto deleted = f.owner->lease_current();
    CHECK(admit(*deleted, membership).value.membership == KHAOZ_TILES_ABSENT);
    CHECK_FALSE(deleted->find(tile_key(source_kind, {1, 0})));
    f.desc.region_count = 1;
    REQUIRE(f.apply() == KHAOZ_OK);
    CHECK(f.info.generation == deleted->generation());
    f.desc.region_count = 2;
    f.body<1>(7);
    REQUIRE(f.apply() == KHAOZ_OK);
    const auto restored = f.owner->lease_current();
    const auto* current = find_region(*restored, {1, 0});
    REQUIRE(current);
    CHECK(current->generation() > initial->generation());
    CHECK(admit(*loaded, membership).value.membership == KHAOZ_TILES_RESIDENT);
}

TEST_CASE("ResidentOrderTakesTheDescriptorCauseUnlessAnEditRowChangesMembership" * doctest::test_suite("tiles_patch")) {
    patch_fixture f;
    REQUIRE(f.apply() == KHAOZ_OK);
    const auto initial = f.owner->lease_current();
    const auto order_cause = [&](const version& before) -> std::optional<change_cause> {
        const auto changes = diff(before, *f.owner->lease_current());
        const auto it = std::ranges::find(changes, tile_key(order_kind), &change_entry::key);
        return it == changes.end() ? std::nullopt : std::optional(it->cause);
    };
    auto& b = f.rows[1];
    const auto remove_b = [&](uint8_t cause) {
        b = {};
        b.rx = 1;
        b.action = KHAOZ_TILES_REMOVE;
        b.cause = cause;
    };
    SUBCASE("a full patch after a scoped removal publishes the descriptor cause") {
        remove_b(KHAOZ_WORLDSTORE_RESIDENCY);
        f.residents(false);
        REQUIRE(f.apply() == KHAOZ_OK);
        const auto scoped = f.owner->lease_current();
        CHECK_FALSE(order_cause(*initial));
        f.desc.region_count = 1;
        auto expected = change_cause::residency;
        SUBCASE("residency") {}
        SUBCASE("edit") { expected = change_cause::edit; }
        f.residents(true, static_cast<uint8_t>(expected));
        REQUIRE(f.apply() == KHAOZ_OK);
        CHECK(order_cause(*scoped) == expected);
    }
    SUBCASE("an edit row that changes membership overrides a residency descriptor") {
        remove_b(KHAOZ_WORLDSTORE_EDIT);
        f.residents(true, KHAOZ_WORLDSTORE_RESIDENCY);
        REQUIRE(f.apply() == KHAOZ_OK);
        CHECK(order_cause(*initial) == change_cause::edit);
    }
    SUBCASE("a reorder of retained residents is an edit despite a residency descriptor") {
        std::swap(f.rows[0], f.rows[1]);
        f.rows[0].ordinal = 0;
        f.rows[1].ordinal = 1;
        f.residents(true, KHAOZ_WORLDSTORE_RESIDENCY);
        REQUIRE(f.apply() == KHAOZ_OK);
        CHECK(order_cause(*initial) == change_cause::edit);
    }
    SUBCASE("a load ahead of a retained resident keeps a residency descriptor") {
        remove_b(KHAOZ_WORLDSTORE_RESIDENCY);
        f.residents(true, KHAOZ_WORLDSTORE_RESIDENCY);
        REQUIRE(f.apply() == KHAOZ_OK);
        const auto alone = f.owner->lease_current();
        f.body<1>(7);
        b.cause = KHAOZ_WORLDSTORE_RESIDENCY;
        std::swap(f.rows[0], f.rows[1]);
        f.rows[0].ordinal = 0;
        f.rows[1].ordinal = 1;
        REQUIRE(f.apply() == KHAOZ_OK);
        CHECK(order_cause(*alone) == change_cause::residency);
    }
    SUBCASE("an unchanged order publishes nothing") {
        f.residents(true, KHAOZ_WORLDSTORE_RESIDENCY);
        REQUIRE(f.apply() == KHAOZ_OK);
        CHECK(f.info.generation == initial->generation());
        CHECK_FALSE(order_cause(*initial));
    }
    SUBCASE("a missing or invalid cause fails before publication") {
        f.body<1>(37);
        SUBCASE("missing with all residents") { f.desc.has_order_cause = 0; }
        SUBCASE("unknown cause") { f.desc.order_cause = KHAOZ_WORLDSTORE_RESIDENCY + 1; }
        SUBCASE("unknown presence") { f.desc.has_order_cause = 2; }
        SUBCASE("present without all residents") { f.desc.all_residents = 0; }
        SUBCASE("cause without presence") {
            f.residents(false);
            f.desc.order_cause = KHAOZ_WORLDSTORE_RESIDENCY;
        }
        SUBCASE("reserved") { f.desc.reserved[5] = 1; }
        CHECK(f.apply() == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(f.owner->lease_current()->generation() == initial->generation());
    }
}

TEST_CASE("ReloadRequiresSourceTombstoneBeforeResidentDeletion" * doctest::test_suite("tiles_patch")) {
    patch_fixture f;
    const auto unloaded = encode_manifest_rows(with_unloaded_b());
    f.desc.header = data_of(unloaded);
    f.desc.header_bytes = static_cast<uint32_t>(unloaded.size());
    f.desc.region_count = 1;
    REQUIRE(f.apply() == KHAOZ_OK);
    REQUIRE_FALSE(f.error.admission_reason);
    const auto original = f.owner->lease_current();
    const auto membership = request(KHAOZ_TILES_MEMBERSHIP);
    REQUIRE(admit(*original, membership).value.membership == KHAOZ_TILES_UNLOADED);
    f.desc.header = data_of(f.header);
    f.desc.header_bytes = static_cast<uint32_t>(f.header.size());
    f.desc.region_count = 2;
    auto& b = f.rows[1];
    b.cause = KHAOZ_WORLDSTORE_RESIDENCY;
    REQUIRE(f.apply() == KHAOZ_OK);
    CHECK(f.error.admission_reason == KHAOZ_TILES_INCOMPLETE_SCOPE);
    CHECK(f.error.rx == 1);
    CHECK(f.error.rz == 0);
    REQUIRE(f.owner->lease_current()->generation() == original->generation());
    b.source_action = KHAOZ_TILES_REMOVE;
    REQUIRE(f.apply() == KHAOZ_OK);
    REQUIRE_FALSE(f.error.admission_reason);
    const auto loaded = f.owner->lease_current();
    CHECK(admit(*loaded, membership).value.membership == KHAOZ_TILES_RESIDENT);
    const auto source = tile_key(source_kind, {1, 0});
    CHECK_FALSE(loaded->find(source));
    const auto changes = diff(*original, *loaded);
    const auto removed = std::ranges::find(changes, source, &change_entry::key);
    REQUIRE(removed != changes.end());
    CHECK(removed->kind == change_kind::removed);
    CHECK(removed->cause == change_cause::residency);
    CHECK(removed->generation == loaded->generation());
    b = {};
    b.rx = 1;
    b.action = KHAOZ_TILES_REMOVE;
    REQUIRE(f.apply() == KHAOZ_OK);
    REQUIRE_FALSE(f.error.admission_reason);
    const auto deleted = f.owner->lease_current();
    CHECK(admit(*deleted, membership).value.membership == KHAOZ_TILES_ABSENT);
    CHECK_FALSE(find_region(*deleted, {1, 0}));
}

TEST_CASE("OtherFamilyCannotPublishOrReadTiles" * doctest::test_suite("tiles_patch")) {
    patch_fixture fixture;
    fixture.owner->draft<admission_block>(tile_key(admission_kind), change_cause::edit).value.family = family::map;
    const auto other = fixture.owner->publish();
    CHECK(admit(*other, request(KHAOZ_TILES_RESIDENTS)).reason == KHAOZ_TILES_WRONG_FAMILY);
    REQUIRE(fixture.apply() == KHAOZ_OK);
    CHECK(fixture.error.admission_reason == KHAOZ_TILES_WRONG_FAMILY);
    CHECK(fixture.owner->lease_current()->generation() == other->generation());
}

TEST_CASE("PatchOutputsRespectEveryRowAndCanonicalSpan" * doctest::test_suite("tiles_patch")) {
    patch_fixture fixture;
    auto& desc = fixture.desc;
    khaoz_tiles_publication_info publication{};
    khaoz_tiles_refusal refusal{};
    publication.lineage = 0x52;
    refusal.present = 0x73;
    const auto apply = [&](auto* info) { return khaoz_tiles_apply_patch(0, &desc, info, &refusal); };
    SUBCASE("descriptor and outputs") {
        khaoz::test::OwnedWorldDocument owned;
        khaoz_tiles_patch_desc empty{};
        empty.byte_size = sizeof(empty);
        empty.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        empty.tag = KHAOZ_TILES_TRUSTED_LIVE;
        const auto send = [&](auto* info, auto* error) {
            return khaoz_tiles_apply_patch(owned.token, &empty, info, error);
        };
        constexpr auto info_alignment = alignof(khaoz_tiles_publication_info);
        alignas(khaoz_tiles_patch_desc) alignas(khaoz_tiles_publication_info)
            std::array<std::byte, info_alignment + sizeof(empty) + sizeof(publication)>
                input{};
        std::memcpy(input.data(), &empty, sizeof(empty));
        const auto saved_input = input;
        const void* descriptor = input.data();
        void* overlapping_info = input.data() + info_alignment;
        CHECK(khaoz_tiles_apply_patch(owned.token, static_cast<const khaoz_tiles_patch_desc*>(descriptor),
                                      static_cast<khaoz_tiles_publication_info*>(overlapping_info),
                                      &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(input == saved_input);
        CHECK(refusal.present == 0);
        CHECK(send(&publication, static_cast<khaoz_tiles_refusal*>(nullptr)) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(publication.lineage == 0);
        refusal.present = 1;
        CHECK(send(static_cast<khaoz_tiles_publication_info*>(nullptr), &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(refusal.present == 0);
        REQUIRE(send(&publication, &refusal) == KHAOZ_OK);
        CHECK(publication.lineage != 0);
        CHECK(publication.lineage != owned.token);
        CHECK(refusal.present == 0);
        constexpr auto refusal_alignment = alignof(khaoz_tiles_refusal);
        alignas(khaoz_tiles_publication_info) alignas(khaoz_tiles_refusal)
            std::array<std::byte, refusal_alignment + sizeof(khaoz_tiles_refusal)>
                outputs{};
        outputs.fill(std::byte{0xA5});
        const auto saved_outputs = outputs;
        void* info_output = outputs.data();
        void* refusal_output = outputs.data() + refusal_alignment;
        CHECK(send(static_cast<khaoz_tiles_publication_info*>(info_output),
                   static_cast<khaoz_tiles_refusal*>(refusal_output)) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(outputs == saved_outputs);
    }
    SUBCASE("region array") {
        alignas(khaoz_tiles_patch_region) std::array<std::byte, sizeof(fixture.rows)> storage{};
        std::memcpy(storage.data(), fixture.rows.data(), storage.size());
        const auto before = storage;
        void* data = storage.data();
        desc.regions = static_cast<khaoz_tiles_patch_region*>(data);
        CHECK(apply(static_cast<khaoz_tiles_publication_info*>(data)) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(storage == before);
        CHECK(refusal.present == 0);
    }
    SUBCASE("refusal overlaps input") {
        SUBCASE("header") {
            desc.header = &refusal.present;
            desc.header_bytes = 1;
        }
        SUBCASE("catalog") {
            desc.catalog = &refusal.present;
            desc.catalog_bytes = 1;
        }
        SUBCASE("last region") {
            fixture.rows.back().rows = &refusal.present;
            fixture.rows.back().row_bytes = 1;
        }
        CHECK(apply(&publication) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(publication.lineage == 0);
        CHECK(refusal.present == 0x73);
    }
    SUBCASE("last table of planes") {
        alignas(khaoz_tiles_shared_plane) std::array<std::byte, sizeof(khaoz_tiles_shared_plane)> storage{};
        storage.fill(std::byte{0x52});
        const auto before = storage;
        void* data = storage.data();
        desc.tag = KHAOZ_TILES_SHARED_LIVE;
        fixture.rows.back().planes = static_cast<const khaoz_tiles_shared_plane*>(data);
        fixture.rows.back().plane_count = 1;
        SUBCASE("under the publication") {
            CHECK(apply(static_cast<khaoz_tiles_publication_info*>(data)) == KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(refusal.present == 0);
        }
        SUBCASE("under the refusal") {
            CHECK(khaoz_tiles_apply_patch(0, &desc, &publication, static_cast<khaoz_tiles_refusal*>(data)) ==
                  KHAOZ_ERROR_INVALID_ARGUMENT);
            CHECK(publication.lineage == 0);
        }
        CHECK(storage == before);
    }
    SUBCASE("last canonical") {
        void* data = &publication.lineage;
        fixture.rows.back().canonical = static_cast<const uint8_t*>(data);
        fixture.rows.back().canonical_bytes = 1;
        CHECK(apply(&publication) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK(publication.lineage == 0x52);
        CHECK(refusal.present == 0);
    }
}

TEST_CASE("APatchCannotDraftOverAHandOver" * doctest::test_suite("tiles_patch")) {
    auto input = khaoz::test::empty_world();
    input.residents.push_back(khaoz::test::empty_region({0, 0}));
    for (const bool already_shown : {false, true}) {
        CAPTURE(already_shown);
        khaoz::test::handover_document world;
        if (already_shown)
            world.publish(world.prepare_world(input));
        const auto base = world.newest();
        const auto before = world.writer().lease_current();
        const auto hidden = world.prepare_world(input);
        const auto held = measure_blocks();
        khaoz_tiles_patch_desc patch{};
        patch.byte_size = sizeof(patch);
        patch.abi_version = KHAOZ_NATIVE_ABI_VERSION;
        patch.lineage = base.lineage;
        patch.expected_base = base.generation;
        patch.prior_binding = base.binding;
        patch.tag = KHAOZ_TILES_TRUSTED_LIVE;
        khaoz_tiles_publication_info info{};
        khaoz_tiles_refusal refused{};
        CHECK(khaoz_tiles_apply_patch(world.token(), &patch, &info, &refused) == KHAOZ_OK);
        khaoz::test::check_reason(refused, KHAOZ_TILES_STALE_BASE);
        CHECK(info.generation == 0);
        CHECK(world.writer().lease_current().get() == before.get());
        CHECK(world.writer().lease_newest().get() == hidden.snapshot.get());
        CHECK(measure_blocks() == held);
        world.publish(hidden);
        patch.lineage = hidden.context.expected_lineage;
        patch.expected_base = hidden.snapshot->generation();
        patch.prior_binding = hidden.context.expected_binding;
        CHECK(khaoz_tiles_apply_patch(world.token(), &patch, &info, &refused) == KHAOZ_OK);
        khaoz::test::check_reason(refused, KHAOZ_TILES_STALE_BASE);
        CHECK(world.writer().publish(*hidden.snapshot));
        CHECK(world.writer().lease_current().get() == hidden.snapshot.get());
    }
}

TEST_CASE("AScopedPatchLeavesTheCatalogAttemptOpen" * doctest::test_suite("tiles_patch")) {
    khaoz::test::patched_world world(KHAOZ_TILES_TRUSTED_LIVE);
    const std::string path = "world.json", source_text = R"({"formatVersion":1,"id":"catalog"})";
    const khaoz_tiles_manifest_desc header{sizeof(header),
                                           KHAOZ_NATIVE_ABI_VERSION,
                                           data_of(path),
                                           data_of(source_text),
                                           static_cast<std::uint32_t>(path.size()),
                                           static_cast<std::uint32_t>(source_text.size()),
                                           KHAOZ_TILES_ORIGINAL,
                                           0};
    REQUIRE(khaoz_tiles_read_manifest(world.owner.token, &header, &world.info, &world.refusal) == KHAOZ_OK);
    REQUIRE(world.refusal.present == 0);
    REQUIRE(khaoz_tiles_begin_catalog(world.owner.token, 2, &world.info, &world.refusal) == KHAOZ_OK);
    REQUIRE(world.refusal.present == 0);
    world.desc.lineage = world.info.lineage;
    world.desc.expected_base = world.info.generation;
    world.desc.prior_binding = world.info.binding;
    world.desc.all_residents = world.desc.has_order_cause = world.desc.order_cause = 0;
    world.desc.header = nullptr;
    world.desc.header_bytes = 0;
    REQUIRE(world.send() == KHAOZ_OK);
    khaoz::test::check_reason(world.refusal, KHAOZ_TILES_CATALOG_UNAVAILABLE);
    const std::string name = "a", bytes = "{}";
    const khaoz_tiles_catalog_source source{
        sizeof(source), KHAOZ_NATIVE_ABI_VERSION, data_of(name), data_of(bytes), 1, 2, 1, 0};
    REQUIRE(khaoz_tiles_load_catalog_source(world.owner.token, 0, &source, &world.info, &world.refusal) == KHAOZ_OK);
    REQUIRE(world.refusal.present == 0);
    REQUIRE(khaoz_tiles_finish_catalog(world.owner.token, &world.info, &world.refusal) == KHAOZ_OK);
    khaoz::test::check_reason(world.refusal, KHAOZ_TILES_CATALOG_INCOMPLETE);
}

TEST_CASE("PatchAndLeaseBoundariesRestoreHostileControlsAndClearFailures" * doctest::test_suite("tiles_patch")) {
    khaoz::test::OwnedWorldDocument doc;
    patch_fixture fixture;
    auto& d = fixture.desc;
    khaoz_tiles_refusal refusal{};
    khaoz_tiles_publication_info publication{};
    const khaoz::test::RestoreFpEnvironment restore;
    khaoz::test::set_upward_with_flush();
    const auto before = khaoz::test::observe_fp();
    auto flags = khaoz::test::seed_fp_exceptions();
    REQUIRE(khaoz_tiles_apply_patch(doc.token, &d, &publication, &refusal) == KHAOZ_OK);
    khaoz::test::check_fp_unchanged(before, flags);
    const auto lineage = publication.lineage;
    REQUIRE(lineage != 0);
    CHECK(lineage != doc.token);
    --d.byte_size;
    flags = khaoz::test::seed_fp_exceptions();
    CHECK(khaoz_tiles_apply_patch(doc.token, &d, &publication, &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    khaoz::test::check_fp_unchanged(before, flags);
    CHECK(publication.lineage == 0);
    CHECK(refusal.present == 0);
    khaoz::test::RetainedLease lease;
    khaoz_worldstore_lease_info held{};
    REQUIRE(khaoz_worldstore_lease_current(doc.token, &held) == KHAOZ_OK);
    lease.token = held.lease;
    auto req = request(KHAOZ_TILES_FIELDS);
    req.byte_size = static_cast<uint32_t>(sizeof(req));
    req.abi_version = KHAOZ_NATIVE_ABI_VERSION;
    req.context = {static_cast<uint32_t>(sizeof(req.context)), KHAOZ_NATIVE_ABI_VERSION, lineage, 0};
    khaoz_tiles_admission_result result{};
    flags = khaoz::test::seed_fp_exceptions();
    REQUIRE(khaoz_tiles_check_admission(lease.token, &req, &result, &refusal) == KHAOZ_OK);
    khaoz::test::check_fp_unchanged(before, flags);
    CHECK(result.admitted == 1);
    void* context_storage = &req.context;
    refusal.present = 0x52;
    CHECK(khaoz_tiles_check_admission(lease.token, &req, static_cast<khaoz_tiles_admission_result*>(context_storage),
                                      &refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(req.context.expected_lineage == lineage);
    CHECK(refusal.present == 0);
    --req.context.abi_version;
    flags = khaoz::test::seed_fp_exceptions();
    CHECK(khaoz_tiles_check_admission(lease.token, &req, &result, &refusal) == KHAOZ_ERROR_UNSUPPORTED);
    khaoz::test::check_fp_unchanged(before, flags);
    CHECK(result.admitted == 0);
    CHECK(refusal.detail == 0);
}

} // namespace
