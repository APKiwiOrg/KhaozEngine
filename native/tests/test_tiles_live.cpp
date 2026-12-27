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
    if (step == 7009) {
        CHECK(decode_live(scope, input, patch, refusal) == KHAOZ_ERROR_INVALID_ARGUMENT);
        return std::string(bytes);
    }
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
