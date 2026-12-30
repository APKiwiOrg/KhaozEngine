#include "common/fp_scope.hpp"
#include "fp_test_environment.hpp"
#include "tiles_file_fixture.hpp"
#include "tiles_product_fixture.hpp"
#include "tiles_save_disk_model.hpp"
#include "worlddata/tiles/byte_codec.hpp"
#include "worlddata/tiles/file_limits.hpp"
#include "worlddata/tiles/manifest_rows.hpp"
#include "worlddata/tiles/region_read.hpp"
#include "worlddata/tiles/region_write.hpp"
#include "worlddata/tiles/world_file.hpp"
#include "worldstore_checks.hpp"

#include <fstream>
#include <iterator>
#include <limits>
#include <ostream>

namespace khaoz::worlddata::tiles {

constexpr std::string_view region_fault = "save-probe-region";
constexpr std::string_view manifest_fault = "save-probe-manifest";

khaoz_status prepare_save_with_readback_probe(const fp::FpScope& scope, const save_plan_request& request,
                                              save_file_ops& fs, std::optional<prepared_commit>& result,
                                              refusal_detail& refusal);

khaoz_status probe_readback_region(const fp::FpScope& scope, const region_input& input, std::int32_t planes,
                                   region_block& result, refusal_detail& refusal) {
    const auto status = decode_region_body(scope, input, planes, result, refusal);
    if (status == KHAOZ_OK && input.source_name.starts_with(region_fault))
        ++result.coord.rz;
    return status;
}

khaoz_status probe_readback_manifest(const fp::FpScope& scope, manifest_input input, manifest& result,
                                     refusal_detail& refusal) {
    const auto status = parse_manifest(scope, input, result, refusal);
    if (status == KHAOZ_OK && input.source_name.starts_with(manifest_fault) && result.display_name)
        result.display_name = std::string("changed after decoding");
    return status;
}

} // namespace khaoz::worlddata::tiles

namespace {

namespace test = khaoz::test;
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

constexpr std::string_view raw_region = " { \"rx\":0, \"rz\":0, \"planes\":[null] }\n";
constexpr std::string_view minimal_manifest = R"({"formatVersion":1,"id":"save-plan","planeCount":1})";

std::string raw_digest(std::string_view text) { return digest_hex(sha256(std::as_bytes(std::span(text)))); }

std::string destination_manifest(std::string_view region, std::int32_t planes = 1) {
    return R"({"formatVersion":1,"id":"save-plan","planeCount":)" + std::to_string(planes) +
           R"(,"regions":[{"rx":0,"rz":0,"hash":")" + raw_digest(region) + R"("}]})";
}

test::product_input save_document(bool resident, std::int32_t planes = 1) {
    auto input = test::empty_world(planes);
    input.header.id = std::string("save-plan");
    if (resident)
        input.residents.push_back(test::empty_region({0, 0}, static_cast<std::size_t>(planes)));
    else
        input.header.regions.emplace().emplace_back(manifest_region{0, 0, raw_digest(raw_region)});
    return input;
}

class prepared_output {
  public:
    ~prepared_output() {
        for (const auto token : {value.plan, value.next_world, value.previous_world})
            if (token)
                khaoz_tiles_release_file(token);
        if (refusal.detail)
            khaoz_tiles_release_refusal(refusal.detail);
    }

    khaoz_tiles_save_prepared value{};
    khaoz_tiles_refusal refusal{};
};

class destination {
  public:
    void acquire(test::file_token_owner& out) {
        khaoz_tiles_folder_id identity{};
        std::uint32_t exclusive = 0;
        REQUIRE(khaoz_tiles_lock_world(&files.path, 0, &out.token, &identity, &exclusive, &files.refusal) == KHAOZ_OK);
        REQUIRE_FALSE(files.refusal.present);
    }

    void write_region(std::string_view bytes) {
        std::filesystem::create_directory(files.folder.path / "regions");
        files::test::put_file(files.folder.path / "regions" / "r_0_0.json", bytes);
    }

    khaoz_tiles_file_revision capture(test::file_token_owner& loaded) {
        test::file_token_owner captured;
        files.capture(captured);
        khaoz_tiles_file_world_info info{};
        REQUIRE(khaoz_tiles_open_world(captured.token, nullptr, &loaded.token, &info, &files.refusal) == KHAOZ_OK);
        REQUIRE_FALSE(files.refusal.present);
        return info.revision;
    }

    test::file_fixture files;
};

khaoz_tiles_save_version_input request(const test::product_publication& world) {
    khaoz_tiles_save_version_input input{};
    input.byte_size = sizeof(input);
    input.abi_version = khaoz_native_abi_version();
    input.lease = world.lease.token;
    input.expected_lineage = world.context.expected_lineage;
    return input;
}

khaoz_status prepare(khaoz_worldstore_token lock, const khaoz_tiles_save_version_input& input,
                     prepared_output& output) {
    return khaoz_tiles_plan_version_save(lock, &input, &output.value, &output.refusal);
}

void require_plan(khaoz_worldstore_token lock, const khaoz_tiles_save_version_input& input, prepared_output& output) {
    REQUIRE(prepare(lock, input, output) == KHAOZ_OK);
    CAPTURE(output.refusal.reason);
    REQUIRE_FALSE(output.refusal.present);
    REQUIRE(output.value.plan);
    REQUIRE(output.value.next_world);
}

TEST_CASE("An uncommitted plan owns the lock and performs no disk writes" * doctest::test_suite("tiles_save_plan")) {
    test::product_document document;
    const auto world = document.publish(save_document(true));
    const auto input = request(world);
    destination target;
    target.files.write_manifest(minimal_manifest);
    {
        test::file_token_owner lock;
        target.acquire(lock);
        prepared_output plan;
        require_plan(lock.token, input, plan);
        CHECK(test::file_data(plan.value.previous_world, KHAOZ_TILES_FILE_MANIFEST_BYTES) == minimal_manifest);
        CHECK(plan.value.previous_revision.state == static_cast<std::uint32_t>(KHAOZ_TILES_REVISION_PRESENT));
        const auto preview = test::file_data(plan.value.next_world, KHAOZ_TILES_FILE_MANIFEST_BYTES);
        CHECK(preview != minimal_manifest);
        CHECK(test::file_data(plan.value.plan, KHAOZ_TILES_FILE_SAVE_RECEIPT).size() == 80);
        prepared_output blocked;
        CHECK(prepare(lock.token, input, blocked) == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK_FALSE(blocked.value.plan);
        REQUIRE(khaoz_tiles_release_file(std::exchange(lock.token, 0)) == KHAOZ_OK);
        test::file_token_owner contender;
        khaoz_tiles_folder_id identity{};
        std::uint32_t exclusive = 0;
        REQUIRE(khaoz_tiles_lock_world(&target.files.path, 0, &contender.token, &identity, &exclusive,
                                       &blocked.refusal) == KHAOZ_OK);
        CHECK(blocked.refusal.reason == static_cast<std::uint32_t>(KHAOZ_TILES_REASON_WORLD_SAVE_LOCK_BUSY));
    }
    test::file_token_owner lock_after;
    target.acquire(lock_after);
    test::file_token_owner captured;
    target.files.capture(captured);
    CHECK(test::file_data(captured.token, KHAOZ_TILES_FILE_MANIFEST_BYTES) == minimal_manifest);
    CHECK_FALSE(std::filesystem::exists(target.files.folder.path / "regions"));
}

TEST_CASE("A carried region requires the selected target file and the new layout" *
          doctest::test_suite("tiles_save_plan")) {
    destination target;
    bool resident = false;
    std::int32_t planes = 1;
    std::uint32_t expected = 0;
    auto manifest = destination_manifest(raw_region);
    std::string_view body = raw_region;
    SUBCASE("Keep a carried region with matching raw bytes") {}
    SUBCASE("A destination manifest that omits the region cannot name a carried file") {
        manifest = minimal_manifest;
        expected = KHAOZ_TILES_REASON_WORLD_SAVE_REQUIRES_LOADED_REGIONS;
    }
    SUBCASE("Changed bytes of a carried region are refused with its coordinate") {
        body = "corrupt";
        expected = KHAOZ_TILES_REASON_WORLD_SAVE_REGION_UNAVAILABLE;
    }
    SUBCASE("A carried region with the right hash cannot enter an incompatible layout") {
        planes = 2;
        expected = KHAOZ_TILES_REASON_REGION_PLANE_COUNT_MISMATCH;
    }
    SUBCASE("A resident region can repair damaged bytes") {
        body = "corrupt";
        resident = true;
    }
    target.files.write_manifest(manifest);
    target.write_region(body);
    test::product_document document;
    const auto world = document.publish(save_document(resident, planes));
    const auto input = request(world);
    test::file_token_owner lock;
    target.acquire(lock);
    prepared_output output;
    REQUIRE(prepare(lock.token, input, output) == KHAOZ_OK);
    CHECK(output.refusal.reason == expected);
    CHECK(static_cast<bool>(output.value.plan) == (expected == 0));
    if (expected != 0) {
        CHECK((output.refusal.scalar_presence & KHAOZ_TILES_HAS_REGION) != 0);
        CHECK(output.refusal.rx == 0);
        CHECK(output.refusal.rz == 0);
    }
}

TEST_CASE("A tracked destination takes either known revision and force refuses a third" *
          doctest::test_suite("tiles_save_plan")) {
    destination target;
    target.files.write_manifest(minimal_manifest);
    test::file_token_owner baseline;
    const auto baseline_revision = target.capture(baseline);
    target.files.write_manifest(std::string(minimal_manifest) + '\n');
    test::file_token_owner uncertain;
    const auto uncertain_revision = target.capture(uncertain);

    std::uint32_t flags = KHAOZ_TILES_SAVE_FORCE;
    bool refused = false;
    SUBCASE("The original revision is still present") { target.files.write_manifest(minimal_manifest); }
    SUBCASE("The attempted revision won") {}
    SUBCASE("A third revision requires an explicit replacement") {
        target.files.write_manifest(std::string(minimal_manifest) + "\n\n");
        refused = true;
    }
    SUBCASE("A complete replacement accepts an unfamiliar revision") {
        target.files.write_manifest(std::string(minimal_manifest) + "\n\n");
        flags |= KHAOZ_TILES_SAVE_REPLACE;
    }
    test::product_document document;
    const auto world = document.publish(save_document(true));
    auto input = request(world);
    input.baseline = baseline_revision;
    input.uncertain = uncertain_revision;
    input.baseline_world = baseline.token;
    input.uncertain_world = uncertain.token;
    input.flags = flags | KHAOZ_TILES_SAVE_BASELINE_KNOWN | KHAOZ_TILES_SAVE_UNCERTAIN_KNOWN | KHAOZ_TILES_SAVE_HOME;
    test::file_token_owner lock;
    target.acquire(lock);
    prepared_output output;
    REQUIRE(prepare(lock.token, input, output) == KHAOZ_OK);
    CHECK(static_cast<bool>(output.value.plan) != refused);
    if (refused) {
        CHECK(output.refusal.reason == static_cast<std::uint32_t>(KHAOZ_TILES_REASON_WORLD_CHANGED_ON_DISK));
        CHECK(test::file_refusal_number<std::uint8_t>(output.refusal, KHAOZ_TILES_FIELD_DISK_REGION_COMPARABLE) == 1);
        CHECK(test::file_refusal_number<std::uint8_t>(output.refusal, KHAOZ_TILES_FIELD_DISK_OTHER_MANIFEST) == 0);
    }
}

TEST_CASE("A save plan refuses invalid authored content before creating any file" *
          doctest::test_suite("tiles_save_plan")) {
    auto authored = save_document(true);
    bool unnamed = false;
    SUBCASE("A resident marker has no name") {
        authored.residents.front().markers.emplace_back().name.reset();
        unnamed = true;
    }
    SUBCASE("The header has an infinite plane height") {
        authored.header.plane_height = std::numeric_limits<float>::infinity();
    }
    test::product_document document;
    const auto world = document.publish(authored);
    destination target;
    target.files.write_manifest(minimal_manifest);
    test::file_token_owner lock;
    target.acquire(lock);
    prepared_output output;
    REQUIRE(prepare(lock.token, request(world), output) == KHAOZ_OK);
    CHECK_FALSE(output.value.plan);
    REQUIRE(output.refusal.present);
    if (unnamed) {
        CHECK(output.refusal.reason == static_cast<std::uint32_t>(KHAOZ_TILES_WRITE_MARKER_NAME_MISSING));
        CHECK((output.refusal.scalar_presence & KHAOZ_TILES_HAS_REGION) != 0);
    } else {
        CHECK(output.refusal.reason == static_cast<std::uint32_t>(KHAOZ_TILES_WRITE_NUMBER_NOT_FINITE));
        CHECK(test::file_refusal_text(output.refusal, KHAOZ_TILES_FIELD_FIELD) == "planeHeight");
    }
    CHECK_FALSE(std::filesystem::exists(target.files.folder.path / "regions"));
    test::file_token_owner capture;
    target.files.capture(capture);
    CHECK(test::file_data(capture.token, KHAOZ_TILES_FILE_MANIFEST_BYTES) == minimal_manifest);
}

TEST_CASE("A null marker list invalidates the destination metadata without losing live markers" *
          doctest::test_suite("tiles_save_plan")) {
    destination target;
    auto broken = destination_manifest(raw_region);
    broken.pop_back();
    broken += R"(,"markers":null})";
    target.files.write_manifest(broken);
    target.write_region(raw_region);
    test::file_token_owner lock;
    target.acquire(lock);

    bool resident = true;
    SUBCASE("A fully resident world rebuilds the hashes and marker index") {}
    SUBCASE("An unloaded region cannot trust the unusable destination manifest") { resident = false; }
    auto authored = save_document(resident);
    if (resident) {
        auto& marker = authored.residents.front().markers.emplace_back();
        marker.name = std::string("spawn");
        marker.x = 1;
        marker.z = 2;
    }
    test::product_document document;
    const auto world = document.publish(authored);
    auto input = request(world);
    input.flags = std::uint32_t{KHAOZ_TILES_SAVE_HOME} | std::uint32_t{KHAOZ_TILES_SAVE_BASELINE_KNOWN};
    input.baseline.state = KHAOZ_TILES_REVISION_PRESENT;
    const auto digest = sha256(std::as_bytes(std::span(broken)));
    std::ranges::transform(digest, input.baseline.digest.bytes,
                           [](std::byte byte) { return std::to_integer<std::uint8_t>(byte); });

    prepared_output output;
    REQUIRE(prepare(lock.token, input, output) == KHAOZ_OK);
    CHECK_FALSE(output.value.previous_world);
    if (resident) {
        REQUIRE(output.value.plan);
        CHECK_FALSE(output.refusal.present);
        CHECK(output.value.previous_revision.state == static_cast<std::uint32_t>(KHAOZ_TILES_REVISION_PRESENT));
        CHECK(std::ranges::equal(digest, std::as_bytes(std::span(output.value.previous_revision.digest.bytes))));
        manifest next;
        REQUIRE(decode_manifest_rows(test::file_data(output.value.next_world, KHAOZ_TILES_FILE_MANIFEST_ROWS), next));
        const auto* row = next.find_region(0, 0);
        REQUIRE(row);
        CHECK(file_text(required_row(row->hash)) != raw_digest(raw_region));
        const auto marker = next.find_marker(manifest_text(std::string("spawn")));
        CHECK(required_row(marker).x == 1);
        CHECK(required_row(marker).z == 2);
    } else {
        CHECK_FALSE(output.value.plan);
        CHECK(output.refusal.reason ==
              static_cast<std::uint32_t>(KHAOZ_TILES_REASON_WORLD_SAVE_REQUIRES_LOADED_REGIONS));
        CHECK((output.refusal.scalar_presence & KHAOZ_TILES_HAS_REGION) != 0);
        CHECK(output.refusal.rx == 0);
        CHECK(output.refusal.rz == 0);
    }
}

TEST_CASE("A retry completes known deletions and preserves an unlisted normal file" *
          doctest::test_suite("tiles_save_commit")) {
    destination target;
    bool won = true;
    bool old_bytes = true;
    SUBCASE("The attempt lost and never authorized deletion of its addition") { won = false; }
    SUBCASE("The attempt won and left a verified normal file") {}
    SUBCASE("The attempt won but a different file occupies the former normal name") { old_bytes = false; }
    const auto populated = destination_manifest(raw_region);
    const std::string empty_text(minimal_manifest);
    const auto& prior = won ? populated : empty_text;
    const auto& attempted = won ? empty_text : populated;
    target.files.write_manifest(prior);
    target.write_region(won && old_bytes ? raw_region : "a person's unrelated file");
    const auto regions = target.files.folder.path / "regions";
    files::test::put_file(regions / "r_9_0.json", raw_region);
    test::file_token_owner baseline;
    const auto baseline_revision = target.capture(baseline);
    target.files.write_manifest(attempted);
    test::file_token_owner uncertain;
    const auto uncertain_revision = target.capture(uncertain);
    if (!won)
        target.files.write_manifest(prior);

    test::product_document document;
    auto empty = test::empty_world();
    empty.header.id = std::string("save-plan");
    const auto world = document.publish(empty);
    auto input = request(world);
    input.flags = static_cast<uint32_t>(KHAOZ_TILES_SAVE_HOME) |
                  static_cast<uint32_t>(KHAOZ_TILES_SAVE_BASELINE_KNOWN) |
                  static_cast<uint32_t>(KHAOZ_TILES_SAVE_UNCERTAIN_KNOWN);
    input.baseline = baseline_revision;
    input.uncertain = uncertain_revision;
    input.baseline_world = baseline.token;
    input.uncertain_world = uncertain.token;
    test::file_token_owner lock;
    target.acquire(lock);
    prepared_output plan;
    require_plan(lock.token, input, plan);
    khaoz_tiles_save_reply reply{};
    REQUIRE(khaoz_tiles_commit_save(plan.value.plan, &reply) == KHAOZ_OK);
    plan.refusal = reply.refusal;
    REQUIRE(reply.outcome == static_cast<uint32_t>(KHAOZ_TILES_SAVE_SAVED));
    CHECK(std::filesystem::exists(regions / "r_0_0.json") == !(won && old_bytes));
    CHECK(std::filesystem::exists(regions / "r_9_0.json"));
}

TEST_CASE("Create requires an absent world and replace requires every region" *
          doctest::test_suite("tiles_save_plan")) {
    destination target;
    const auto previous = destination_manifest(raw_region);
    target.files.write_manifest(previous);
    target.write_region(raw_region);
    bool resident = true;
    std::uint32_t flags = KHAOZ_TILES_SAVE_CREATE;
    std::uint32_t reason = KHAOZ_TILES_REASON_WORLD_CHANGED_ON_DISK;
    SUBCASE("Create is refused when the locked folder already holds a world") {}
    SUBCASE("Replace is refused even when the destination can supply every carried region") {
        resident = false;
        flags = KHAOZ_TILES_SAVE_REPLACE;
        reason = KHAOZ_TILES_REASON_WORLD_SAVE_REQUIRES_LOADED_REGIONS;
    }
    test::product_document document;
    const auto world = document.publish(save_document(resident));
    auto input = request(world);
    input.flags = flags;
    test::file_token_owner lock;
    target.acquire(lock);
    prepared_output plan;
    REQUIRE(prepare(lock.token, input, plan) == KHAOZ_OK);
    CHECK_FALSE(plan.value.plan);
    CHECK(plan.refusal.reason == reason);
    test::file_token_owner captured;
    target.files.capture(captured);
    CHECK(test::file_data(captured.token, KHAOZ_TILES_FILE_MANIFEST_BYTES) == previous);
    CHECK(std::ranges::distance(std::filesystem::directory_iterator(target.files.folder.path / "regions")) == 1);
}

TEST_CASE("A matching region must pass the JSON admission limit before it can be kept" *
          doctest::test_suite("tiles_save_plan")) {
    bool over_budget = true;
    bool matching_file = true;
    SUBCASE("The over-budget canonical file is present") {}
    SUBCASE("The over-budget region has no file to reuse") { matching_file = false; }
    SUBCASE("An admitted canonical file stays in place") { over_budget = false; }

    auto authored = save_document(true);
    auto& object = authored.residents.front().objects.emplace_back(test::stored_object("oak", {1, 1, 0}));
    if (over_budget)
        object.tags.emplace(file_limits::json_tokens, std::string{});
    test::product_document document;
    const auto world = document.publish(authored);
    refusal_detail error;
    const auto bytes = write_region_file(*world.snapshot, {0, 0}, error);
    REQUIRE(bytes.size() <= file_limits::region_bytes);

    destination target;
    const auto manifest_before = matching_file ? destination_manifest(bytes) : std::string(minimal_manifest);
    target.files.write_manifest(manifest_before);
    if (matching_file)
        target.write_region(bytes);
    test::file_token_owner lock;
    target.acquire(lock);
    prepared_output output;
    const auto status = prepare(lock.token, request(world), output);
    if (over_budget) {
        CHECK(status == KHAOZ_OK);
        CHECK_FALSE(output.value.plan);
        test::check_file_bound(output.refusal, "jsonTokens", file_limits::json_tokens);
        CHECK((output.refusal.scalar_presence & KHAOZ_TILES_HAS_REGION) != 0);
        CHECK(output.refusal.rx == 0);
        CHECK(output.refusal.rz == 0);
        test::file_token_owner captured;
        target.files.capture(captured);
        CHECK(test::file_data(captured.token, KHAOZ_TILES_FILE_MANIFEST_BYTES) == manifest_before);
        const auto regions = target.files.folder.path / "regions";
        CHECK(std::filesystem::exists(regions) == matching_file);
        if (matching_file) {
            CHECK(std::ranges::distance(std::filesystem::directory_iterator(regions)) == 1);
            std::ifstream payload(regions / "r_0_0.json", std::ios::binary);
            const std::string observed(std::istreambuf_iterator<char>{payload}, {});
            CHECK(observed == bytes);
        }
    } else {
        REQUIRE(status == KHAOZ_OK);
        REQUIRE(output.value.plan);
        khaoz_tiles_save_reply reply{};
        REQUIRE(khaoz_tiles_commit_save(output.value.plan, &reply) == KHAOZ_OK);
        output.refusal = reply.refusal;
        CHECK(reply.outcome == static_cast<std::uint32_t>(KHAOZ_TILES_SAVE_SAVED));
        CHECK(reply.promoted == 0);
    }
}

TEST_CASE("An over-size region refusal names its coordinates" * doctest::test_suite("tiles_save_plan")) {
    constexpr region_coord key{-1, 2};
    auto authored = save_document(true);
    auto& body = authored.residents.front();
    body.coord = key;
    auto& object = body.objects.emplace_back(test::stored_object("oak", {-64, 128, 0}));
    constexpr std::size_t escaped_width = 6;
    object.tags.emplace(1, std::string(file_limits::region_bytes / escaped_width + 1, '\x01'));

    test::product_document document;
    const auto world = document.publish(authored);
    destination target;
    target.files.write_manifest(minimal_manifest);
    test::file_token_owner lock;
    target.acquire(lock);
    prepared_output output;
    REQUIRE(prepare(lock.token, request(world), output) == KHAOZ_OK);
    CHECK_FALSE(output.value.plan);
    REQUIRE(output.refusal.present == 1);
    CHECK(output.refusal.reason == static_cast<std::uint32_t>(KHAOZ_TILES_REASON_WORLD_FILE_LIMIT_EXCEEDED));
    CHECK(test::file_refusal_text(output.refusal, KHAOZ_TILES_FIELD_FIELD) == "bytes");
    constexpr auto limit = static_cast<std::int64_t>(file_limits::region_bytes);
    CHECK(test::file_refusal_number<std::int64_t>(output.refusal, KHAOZ_TILES_FIELD_LIMIT) == limit);
    CHECK(test::file_refusal_number<std::int64_t>(output.refusal, KHAOZ_TILES_FIELD_ACTUAL) > limit);
    CHECK((output.refusal.scalar_presence & KHAOZ_TILES_HAS_REGION) != 0);
    CHECK(output.refusal.rx == key.rx);
    CHECK(output.refusal.rz == key.rz);
    CHECK_FALSE(std::filesystem::exists(target.files.folder.path / "regions"));
}

TEST_CASE("Save planning verifies the descriptor and the ownership of its inputs" *
          doctest::test_suite("tiles_save_plan")) {
    destination target, foreign;
    target.files.write_manifest(minimal_manifest);
    foreign.files.write_manifest(minimal_manifest);
    test::file_token_owner foreign_world;
    const auto foreign_revision = foreign.capture(foreign_world);
    test::product_document document;
    auto world = document.publish(save_document(true));
    auto input = request(world);
    test::file_token_owner lock;
    target.acquire(lock);
    auto expected = static_cast<khaoz_status>(KHAOZ_ERROR_INVALID_ARGUMENT);
    bool wrong_lineage = false;
    SUBCASE("Short descriptor") { --input.byte_size; }
    SUBCASE("A lock is not a version lease") {
        input.lease = lock.token;
        expected = KHAOZ_ERROR_WRONG_KIND;
    }
    SUBCASE("A released version lease") {
        REQUIRE(world.lease.release() == KHAOZ_OK);
        expected = KHAOZ_ERROR_STALE_HANDLE;
    }
    SUBCASE("A lease from the wrong lineage") {
        ++input.expected_lineage;
        expected = KHAOZ_OK;
        wrong_lineage = true;
    }
    SUBCASE("A snapshot of another destination") {
        input.flags = KHAOZ_TILES_SAVE_BASELINE_KNOWN;
        input.baseline = foreign_revision;
        input.baseline_world = foreign_world.token;
        expected = KHAOZ_ERROR_WRONG_OWNER;
    }
    prepared_output output;
    CHECK(prepare(lock.token, input, output) == expected);
    CHECK_FALSE(output.value.plan);
    if (wrong_lineage)
        test::check_reason(output.refusal, KHAOZ_TILES_WRONG_LINEAGE);
    test::file_token_owner captured;
    target.files.capture(captured);
    CHECK(test::file_data(captured.token, KHAOZ_TILES_FILE_MANIFEST_BYTES) == minimal_manifest);
    CHECK_FALSE(std::filesystem::exists(target.files.folder.path / "regions"));
}

TEST_CASE("Save planning clears only disjoint output records" * doctest::test_suite("tiles_save_plan")) {
    test::product_document document;
    const auto world = document.publish(save_document(true));
    destination target;
    test::file_token_owner lock;
    target.acquire(lock);
    const auto input = request(world);
    constexpr std::size_t request_at = 0, refusal_at = 512;
    auto prepared_at = request_at;
    auto error_at = refusal_at;
    bool clear_prepared = false;
    bool clear_refusal = false;
    SUBCASE("Prepared output overlaps the input") { clear_refusal = true; }
    SUBCASE("Prepared output overlaps the refusal") { prepared_at = refusal_at; }
    SUBCASE("Prepared output is missing") {
        prepared_at = test::absent;
        clear_refusal = true;
    }
    SUBCASE("The refusal record is missing") {
        prepared_at = 256;
        error_at = test::absent;
        clear_prepared = true;
    }
    test::arena storage(1024);
    storage.put(request_at, input);
    auto expected = storage;
    if (clear_prepared)
        expected.clear(prepared_at, sizeof(khaoz_tiles_save_prepared));
    if (clear_refusal)
        expected.clear(error_at, sizeof(khaoz_tiles_refusal));
    CHECK(khaoz_tiles_plan_version_save(lock.token, storage.at<khaoz_tiles_save_version_input>(request_at),
                                        test::place_in<khaoz_tiles_save_prepared>(storage, prepared_at),
                                        test::place_in<khaoz_tiles_refusal>(storage, error_at)) ==
          KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK(storage.bytes() == expected.bytes());
    CHECK_FALSE(std::filesystem::exists(target.files.folder.path / "world.json"));
}

TEST_CASE("Planning preserves a subnormal tile size under the caller's floating-point mode" *
          doctest::test_suite("tiles_save_plan")) {
    auto authored = save_document(true);
    authored.header.tile_size = std::numeric_limits<float>::denorm_min();
    test::product_document document;
    const auto world = document.publish(authored);
    destination target;
    test::file_token_owner lock;
    target.acquire(lock);
    prepared_output output;
    REQUIRE(test::with_hostile_fp([&] { return prepare(lock.token, request(world), output); }) == KHAOZ_OK);
    REQUIRE_FALSE(output.refusal.present);
    REQUIRE(output.value.next_world);
    const auto layout = test::file_data(output.value.next_world, KHAOZ_TILES_FILE_MANIFEST_BYTES);
    CHECK(layout.find("\"tileSize\": 1E-45,") != std::string::npos);
}

void check_manifest_only(test::save_disk_model& fs) {
    const auto captured =
        fs.read(files::folder_part::root, engine_file_name(u"world.json"), {file_limits::manifest_bytes});
    const auto* previous = std::get_if<files::file_bytes>(&captured);
    REQUIRE(previous);
    CHECK(file_byte_text(previous->bytes) == minimal_manifest);
    CHECK(fs.disk.visible_root.size() == 1);
    CHECK_FALSE(fs.disk.visible_regions);
}

TEST_CASE("A save plan refuses changed decoded values and accepts normalized text" *
          doctest::test_suite("tiles_save_plan")) {
    const khaoz::fp::FpScope scope;
    const region_coord key{2, -1};
    test::product_document document;
    auto input = save_document(true);
    input.header.display_name = std::u16string{u'a', static_cast<char16_t>(0xd800)};
    input.residents.front().coord = key;
    const auto world = document.publish(input);

    std::string_view probe_directory = "save-probe-clean";
    SUBCASE("The decoded region differs") { probe_directory = region_fault; }
    SUBCASE("The decoded manifest differs") { probe_directory = manifest_fault; }
    SUBCASE("The normalized manifest agrees") {}

    const std::u16string directory(probe_directory.begin(), probe_directory.end());
    const auto name = engine_file_name(u"world.json");
    test::save_disk_image disk;
    disk.put(files::folder_part::root, name.text(), minimal_manifest);
    test::save_disk_model fs(std::move(disk));
    const auto save = request(world);
    std::optional<prepared_commit> plan;
    refusal_detail refusal;
    const auto status = prepare_save_with_readback_probe(
        scope, {*world.snapshot, directory, {}, files::durability::local_power_loss, save, {}, {}}, fs, plan, refusal);
    if (probe_directory == region_fault || probe_directory == manifest_fault) {
        CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
        CHECK_FALSE(plan);
        CHECK(refusal.reason == KHAOZ_TILES_REASON_WORLD_SAVE_READ_BACK_MISMATCH);
        if (probe_directory == region_fault) {
            CHECK(refusal.rx == key.rx);
            CHECK(refusal.rz == key.rz);
        }
    } else {
        REQUIRE(status == KHAOZ_OK);
        REQUIRE(plan);
        const auto& decoded = required_row(required_row(plan).next.content);
        CHECK(file_text(required_row(decoded.display_name)) == "a\xef\xbf\xbd");
    }

    check_manifest_only(fs);
}

TEST_CASE("A failed root listing names the world directory" * doctest::test_suite("tiles_save_plan")) {
    const khaoz::fp::FpScope scope;
    const auto manifest_name = engine_file_name(u"world.json");
    test::save_disk_image disk;
    disk.put(files::folder_part::root, manifest_name.text(), minimal_manifest);
    test::save_disk_model fs(std::move(disk), {.deny_root_listing = true});
    test::product_document document;
    const auto world = document.publish(save_document(true));
    const auto save = request(world);
    std::optional<prepared_commit> plan;
    refusal_detail refusal;
    const auto status = prepare_version_save(
        scope, {*world.snapshot, u"save-directory", {}, files::durability::local_power_loss, save, {}, {}}, fs, plan,
        refusal);
    CHECK(status == KHAOZ_ERROR_INVALID_ARGUMENT);
    CHECK_FALSE(plan);
    CHECK(refusal.reason == KHAOZ_TILES_REASON_WORLD_SAVE_IO_FAILED);
    CHECK(refusal.source_name == "save-directory");

    check_manifest_only(fs);
}

TEST_CASE("World cleanup leaves a prefab's closed scratch file available to publish" *
          doctest::test_suite("tiles_save_commit")) {
    destination target;
    target.files.write_manifest(minimal_manifest);
    const auto root = target.files.folder.path;
    const auto pending = root / ".tilewrite-01234567890123456789012345678901.tmp";
    const auto retired = root / "world.json.01234567890123456789012345678901.tmp";
    files::test::put_file(pending, "closed prefab payload");
    files::test::put_file(retired, "an obsolete world scratch file");
    test::product_document document;
    const auto world = document.publish(save_document(true));
    test::file_token_owner lock;
    target.acquire(lock);
    prepared_output plan;
    require_plan(lock.token, request(world), plan);
    khaoz_tiles_save_reply reply{};
    REQUIRE(khaoz_tiles_commit_save(plan.value.plan, &reply) == KHAOZ_OK);
    plan.refusal = reply.refusal;
    REQUIRE(reply.outcome == static_cast<std::uint32_t>(KHAOZ_TILES_SAVE_SAVED));
    CHECK_FALSE(std::filesystem::exists(retired));
    REQUIRE(std::filesystem::exists(pending));
    std::filesystem::rename(pending, root / "prefab.json");
    CHECK(std::filesystem::file_size(root / "prefab.json") == std::string_view("closed prefab payload").size());
}

TEST_CASE("A manifest changed after planning refuses with both exact revision hashes" *
          doctest::test_suite("tiles_save_commit")) {
    destination target;
    target.files.write_manifest(minimal_manifest);
    test::product_document document;
    const auto world = document.publish(save_document(true));
    test::file_token_owner lock;
    target.acquire(lock);
    prepared_output plan;
    require_plan(lock.token, request(world), plan);

    const auto changed = std::string(minimal_manifest) + '\n';
    target.files.write_manifest(changed);
    khaoz_tiles_save_reply reply{};
    REQUIRE(khaoz_tiles_commit_save(plan.value.plan, &reply) == KHAOZ_OK);
    plan.refusal = reply.refusal;
    CHECK(reply.outcome == static_cast<uint32_t>(KHAOZ_TILES_SAVE_REFUSED));
    CHECK(plan.refusal.reason == static_cast<uint32_t>(KHAOZ_TILES_REASON_WORLD_CHANGED_ON_DISK));
    CHECK(test::file_refusal_text(plan.refusal, KHAOZ_TILES_FIELD_EXPECTED_HASH) == raw_digest(minimal_manifest));
    CHECK(test::file_refusal_text(plan.refusal, KHAOZ_TILES_FIELD_ACTUAL_HASH) == raw_digest(changed));
    CHECK_FALSE(std::filesystem::exists(target.files.folder.path / "regions"));
}

} // namespace
