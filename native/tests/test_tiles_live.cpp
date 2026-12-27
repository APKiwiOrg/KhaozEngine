#include "common/fp_scope.hpp"
#include "tiles_format_replay.hpp"
#include "tiles_manifest_frame.hpp"
#include "tiles_region_draft.hpp"
#include "worlddata/tiles/catalog_rows.hpp"
#include "worlddata/tiles/live_input.hpp"
#include "worlddata/tiles/manifest_rows.hpp"
#include "worlddata/tiles/region_rows.hpp"

#include <algorithm>
#include <array>
#include <fstream>
#include <iterator>
#include <ostream>
#include <string>
#include <string_view>

#include <doctest/doctest.h>

namespace khaoz::worlddata::tiles::trace {

std::string replay_live(const khaoz::fp::FpScope& scope, std::uint32_t step, std::string_view bytes,
                        std::optional<std::string_view> canonical) {
    live_view input;
    const live_region_view item{{0, 0}, bytes, canonical};
    if (step == 7001 || step == 7010)
        input.header = bytes;
    else if (step == 7002) {
        input.catalog_action = block_action::replace;
        input.catalog = bytes;
    } else {
        input.regions = std::span(&item, 1);
    }
    refusal_detail refusal;
    patch_image patch;
    REQUIRE(decode_live(scope, input, patch, refusal) == KHAOZ_OK);
    CHECK_FALSE(refusal.reason.has_value());
    if (input.header) {
        REQUIRE(patch.header.has_value());
        const auto& header = required_row(patch.header);
        CHECK(file_text(header.id) == "");
        CHECK(header.clearance_action == block_action::clear);
        return encode_manifest_rows(header);
    } else if (input.catalog) {
        REQUIRE(patch.catalog.has_value());
        const auto& rows = required_row(patch.catalog).rows();
        REQUIRE(rows.materials.size() == 1);
        CHECK(rows.material_index.contains(9));
        CHECK(rows.materials[0].id == 2);
        CHECK(rows.archetype_index.contains(u"oak"));
        return encode_catalog_rows(rows);
    } else {
        REQUIRE(patch.regions.size() == 1);
        const auto& result = patch.regions.front();
        REQUIRE(result.body.has_value());
        CHECK(result.canonical.has_value() == canonical.has_value());
        if (canonical)
            CHECK(required_row(result.canonical) == *canonical);
        const auto& body = required_row(result.body);
        if (step == 7005) {
            REQUIRE(body.planes.size() == 1);
            REQUIRE(body.planes[0].heights.has_value());
            CHECK(required_row(body.planes[0].heights).at(0) == 37);
            CHECK_FALSE(body.markers_covered);
            CHECK_FALSE(result.canonical.has_value());
        }
        return encode_region_rows(body);
    }
}

} // namespace khaoz::worlddata::tiles::trace

namespace {
using namespace khaoz::worlddata;
using namespace khaoz::worlddata::tiles;

TEST_CASE("TrustedRowsMatchFrozenInputs" * doctest::test_suite("tiles_live")) {
    std::ifstream file("fixtures/tiles/inventory.json", std::ios::binary);
    REQUIRE(file.is_open());
    const std::string inventory{std::istreambuf_iterator<char>(file), std::istreambuf_iterator<char>()};
    const auto get = [](json::node object, std::string_view key) {
        return object.find(key, json::duplicate_policy::refuse, json::name_matching::exact).value;
    };
    REQUIRE(json::reader::read(inventory, [&](const khaoz::fp::FpScope& scope, json::node root) {
        std::uint32_t next = 7001;
        get(root, "common").for_each_element([&](std::size_t, json::node entry) {
            if (get(entry, "opcode").number_text() != "8")
                return;
            const auto step = next++;
            CAPTURE(step);
            REQUIRE(get(entry, "step").number_text() == std::to_string(step));
            const auto sides = get(entry, "executingSides");
            REQUIRE(sides.size() == 2);
            sides.for_each_element([&](std::size_t i, json::node side) {
                REQUIRE(side.string() == (i == 0 ? "managed" : "native-live"));
            });
            const auto selector = trace::unhex(get(entry, "input").string());
            REQUIRE(selector.size() == 1);
            REQUIRE(static_cast<std::uint8_t>(selector.front()) == step - 7000);
            const auto expected = trace::unhex(get(entry, "expected").string());
            trace::row_reader reader(std::as_bytes(std::span(expected)));
            REQUIRE(trace::read_frame(reader).step == step);
            reader.end();
            std::optional<std::string_view> canonical;
            const auto payload = get(entry, "liveCanonical");
            if (step == 7003 || step == 7004 || step == 7008) {
                REQUIRE(payload.kind() == json::value_kind::string);
                canonical = payload.string();
            } else {
                REQUIRE(payload.kind() == json::value_kind::missing);
            }
            const auto rows = std::string_view(expected).substr(4);
            CHECK(trace::replay_live(scope, step, rows, canonical) == rows);
        });
        CHECK(next == 7011);
    }));
}

TEST_CASE("LiveCoverageOwnsBytesAndRejectsIncompatibleBodies" * doctest::test_suite("tiles_live")) {
    const khaoz::fp::FpScope scope;
    khaoz::test::region_draft body;
    body.planes.emplace_back().heights.emplace(1, std::int16_t{42});
    auto raw = encode_region_rows(khaoz::test::store_region(body));
    constexpr std::string_view expected_canonical =
        R"({"rx":0,"rz":0,"planes":[{"heights":"KgA="}],"objects":[],"markers":[]})";
    std::string canonical{expected_canonical};
    std::array<live_region_view, 2> entries{{{{}, raw, canonical}, {{1, 0}, {}, {}}}};
    live_view input;
    input.regions = entries;
    patch_image patch;
    refusal_detail refusal;
    REQUIRE(decode_live(scope, input, patch, refusal) == KHAOZ_OK);
    std::ranges::fill(raw, '\0');
    std::ranges::fill(canonical, 'x');
    REQUIRE(patch.regions.size() == 2);
    CHECK_FALSE(patch.regions[1].body.has_value());
    REQUIRE(patch.regions[0].body.has_value());
    const auto& heights = required_row(patch.regions[0].body).planes.at(0).heights;
    REQUIRE(heights.has_value());
    CHECK(required_row(heights).at(0) == 42);
    REQUIRE(patch.regions[0].canonical.has_value());
    CHECK(required_row(patch.regions[0].canonical) == expected_canonical);

    body.markers.emplace_back();
    raw = encode_region_rows(khaoz::test::store_region(body));
    entries[0] = {{}, raw, "stale"};
    CHECK(decode_live(scope, input, patch, refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    body.markers.clear();
    body.markers_covered = false;
    raw = encode_region_rows(khaoz::test::store_region(body));
    entries[0] = {{}, raw, "stale"};
    CHECK(decode_live(scope, input, patch, refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    entries[0].canonical.reset();
    entries[1] = entries[0];
    CHECK(decode_live(scope, input, patch, refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    entries[1].coord.rx = 1;
    CHECK(decode_live(scope, input, patch, refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    entries[1].rows = std::string_view(raw).substr(1);
    CHECK(decode_live(scope, input, patch, refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    entries[1].rows.reset();
    CHECK(decode_live(scope, input, patch, refusal) == KHAOZ_OK);
    CHECK_FALSE(patch.regions[0].canonical.has_value());
    input.all_residents = true;
    CHECK(decode_live(scope, input, patch, refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
    input.all_residents = false;
    input.catalog_action = block_action::clear;
    REQUIRE(decode_live(scope, input, patch, refusal) == KHAOZ_OK);
    CHECK(patch.catalog_action == block_action::clear);
    CHECK_FALSE(patch.catalog.has_value());
    input.catalog_action = block_action::replace;
    CHECK(decode_live(scope, input, patch, refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
}

} // namespace
