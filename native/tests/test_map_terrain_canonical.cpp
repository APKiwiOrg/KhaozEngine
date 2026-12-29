#include "map_prefab_inventory_trace.hpp"
#include "map_terrain_admission.hpp"
#include "worlddata/common/sha256.hpp"
#include "worlddata/map/effective_acquire.hpp"
#include "worlddata/map/effective_context.hpp"
#include "worlddata/map/scene_demand.hpp"
#include "worlddata/map/terrain_canonical.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cstdint>
#include <fstream>
#include <iomanip>
#include <ostream>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <utility>
#include <variant>

namespace {
using namespace map_prefab_inventory_trace;

template <typename T> T integer(std::string_view text) {
    T value{};
    REQUIRE(parse_integer(text, value));
    return value;
}

template <typename T, typename... Extra> T accepted(std::variant<T, refusal, Extra...> result) {
    if (const auto* error = std::get_if<refusal>(&result))
        FAIL(static_cast<unsigned>(error->reason) << " " << error->record_id().view());
    REQUIRE(std::holds_alternative<T>(result));
    return std::get<T>(std::move(result));
}

scene_scope scope_for(std::string_view map, bool border) {
    constexpr static std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
    std::array<float, 4> box{-8, -8, 16, 12};
    if (border) {
        if (map == "cave")
            box = {2, 2.5F, 6, 3.5F};
        else if (map == "stacked")
            box = {6, -3, 8, -1};
        else
            box = {-1, -1, 2, 2};
    }
    return {{{}, {box[0], box[1]}, {box[2], box[3]}, {}, {}, roles, {}, {}},
            {box[0], -64, box[1], box[2], 32, box[3]},
            scene_channels::all};
}

std::shared_ptr<const scoped_acquisition> acquire(std::string_view name, bool tiled, bool border) {
    const auto folder = std::filesystem::path("fixtures/map/maps") / std::string(name);
    auto map = accepted(tiled ? open_map::from_folder((folder / "tiled").string())
                              : open_map::from_file((folder / "whole.json").string()));
    auto lease = std::make_shared<const map_lease>(map->lease());
    const auto& picture = lease->picture();
    const auto assets = accepted(verify_assets(source(*picture.root, name)));
    const auto scene = std::get<std::shared_ptr<const scene_generation>>(scene_generation::capture(*map, assets));
    const auto scope = scope_for(name, border);
    const auto demand = discover_scene(*map, scene, scope);
    REQUIRE(demand.status == scene_status::ready);
    if (!demand.merged) {
        FAIL("scene acquisition did not produce merged terrain inputs");
        return {};
    }
    effective_enumeration_options options;
    options.root_digest = demand.merged->root_digest;
    options.authored = demand.merged->authored;
    const auto root_digest = picture.root->native_digest();
    REQUIRE(std::holds_alternative<std::string>(root_digest));
    options.native_source = effective_source_identity{std::get<std::string>(root_digest), picture.snapshot_id};
    const auto context =
        accepted(build_effective_context(accepted(enumerate_effective_children(picture.root, assets, options))));
    const auto geometry = accepted(composed_source::build(map_lease::of(lease), context->source(), context));
    return accepted(acquire_effective(geometry, {scope.surfaces, {}, 2, 2}));
}

void number(std::ostream& out, exact_value value) { out << value.numerator() << '/' << value.denominator(); }

void point(std::ostream& out, const exact_point& value) {
    number(out, value.x);
    out << ',';
    number(out, value.y);
    out << ',';
    number(out, value.z);
}

void bits(std::ostream& out, float value) {
    out << std::hex << std::setw(8) << std::setfill('0') << std::bit_cast<std::uint32_t>(value) << std::dec;
}

std::string digest(std::span<const terrain_canonical_face* const> rows) {
    khaoz::worlddata::sha256_stream hash;
    for (const auto* value : rows) {
        const auto& row = *value;
        std::ostringstream out;
        const auto& key = row.key;
        out << key.owner << '|';
        if (key.patch)
            out << key.patch->surface_id << ',' << key.patch->slot_x << ',' << key.patch->slot_z;
        else
            out << '-';
        out << '|' << key.primitive << ',' << static_cast<unsigned>(key.parent) << ',' << key.child << ','
            << static_cast<unsigned>(key.side) << ',' << static_cast<unsigned>(row.role) << '|' << row.a << ',' << row.b
            << ',' << row.c << '|';
        bits(out, row.normal.x);
        out << ',';
        bits(out, row.normal.y);
        out << ',';
        bits(out, row.normal.z);
        out << '|' << row.anchor.x << ',' << row.anchor.y << ',' << row.anchor.z << '|';
        point(out, row.triangle[0]);
        out << ';';
        point(out, row.triangle[1]);
        out << ';';
        point(out, row.triangle[2]);
        out << '|' << row.paint.underlay << ',' << row.paint.overlay << ',' << row.paint.overlay_covers << ','
            << row.paint.feather << '\n';
        const auto text = out.str();
        hash.append(std::as_bytes(std::span(text)));
    }
    std::ostringstream out;
    for (const auto byte : hash.digest())
        out << std::hex << std::setw(2) << std::setfill('0') << std::to_integer<unsigned>(byte);
    return out.str();
}
} // namespace

TEST_CASE("acquired terrain faces preserve their exact geometry, order and first preparation refusal" *
          doctest::test_suite("map_terrain_canonical_seeds")) {
    std::ifstream fixture("fixtures/map/terrain-canonical.tsv");
    REQUIRE(fixture.good());
    std::shared_ptr<const scoped_acquisition> acquired;
    std::size_t count = 0;
    for (std::string line; std::getline(fixture, line); ++count) {
        if (line.ends_with('\r'))
            line.pop_back();
        const auto row = columns<11>(line, '\t');
        CAPTURE(line);
        if (count % 3 == 0)
            acquired = acquire(row[0], row[1] == "tiled", row[2] == "border");
        REQUIRE(acquired);
        const auto bytes = row[5] == "OK"                                      ? integer<std::uint64_t>(row[9])
                           : row[5] == "Limit" && row[6] == "MaxPreparedBytes" ? 0
                                                                               : integer<std::uint64_t>(row[3]);
        auto admission = map_terrain_trace::admission({.bytes = bytes, .faces = integer<std::uint64_t>(row[4])});
        const auto result = capture_terrain(acquired->view(), admission);
        if (row[5] == "Limit") {
            REQUIRE(std::holds_alternative<refusal>(result));
            const auto& error = std::get<refusal>(result);
            CHECK(error.reason == refusal_reason::work_capacity_exceeded);
            CHECK(error.budget().view() == row[6]);
            if (row[6] == "MaxPreparedFaces") {
                CHECK(error.actual_count() == integer<std::int64_t>(row[7]));
                CHECK(error.limit() == integer<std::int64_t>(row[8]));
            } else
                CHECK(error.limit() == 0);
        } else if (row[5] == "Invalid") {
            REQUIRE(std::holds_alternative<refusal>(result));
            const auto& error = std::get<refusal>(result);
            CHECK(static_cast<unsigned>(error.reason) == integer<unsigned>(row[6]));
            CHECK(error.record_id().view() == row[7]);
            CHECK(error.surface_id().view() == row[8]);
            if (!row[9].empty())
                CHECK(error.index() == integer<std::int32_t>(row[9]));
            CHECK(error.field_path().view() == row[10]);
        } else {
            REQUIRE(row[5] == "OK");
            if (const auto* error = std::get_if<refusal>(&result))
                FAIL(static_cast<unsigned>(error->reason) << " " << error->record_id().view());
            const auto& faces = std::get<terrain_canonical>(result);
            CHECK(faces.rows.size() == integer<std::size_t>(row[6]));
            CHECK(faces.prepared_faces == integer<std::uint64_t>(row[7]));
            CHECK(faces.peak_bytes <= bytes);
            CHECK(digest(faces.rows) == row[10]);
        }
    }
    CHECK(count == 60);
}
