#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/water_query_prepare.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <charconv>

namespace {

using namespace map_prefab_inventory_trace;
using map_session::number_of;

constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};
constexpr scene_scope scope{
    {{}, {-2.F, -4.F}, {13.F, 5.F}, {}, {}, roles, {}, {}}, {-2, -128, -4, 13, 128, 5}, scene_channels::all};

std::string_view name(water_sample_status value) {
    constexpr std::array<std::string_view, 7> labels{
        "Dry", "Wet", "MissingGeometry", "Ambiguous", "CapacityExceeded", "NotRepresentable", "Invalid"};
    return labels.at(static_cast<std::size_t>(value));
}

std::uint32_t bits(std::string_view text) {
    std::uint32_t value{};
    const auto [end, ec] = std::from_chars(text.data(), text.data() + text.size(), value, 16);
    REQUIRE(ec == std::errc{});
    REQUIRE(end == text.data() + text.size());
    return value;
}

void compare(const water_sample& sample, std::span<const std::string_view, 19> row) {
    CHECK(name(sample.status) == row[4]);
    CHECK(sample.body.value_or("-") == row[5]);
    CHECK(sample.space.value_or("-") == row[6]);
    CHECK(sample.medium.value_or("-") == row[7]);
    CHECK(std::bit_cast<std::uint32_t>(sample.lower_y) == bits(row[8]));
    CHECK(std::bit_cast<std::uint32_t>(sample.upper_y) == bits(row[9]));
    CHECK(std::bit_cast<std::uint32_t>(sample.nominal_y) == bits(row[10]));
    CHECK(sample.free == (row[11] == "1"));
    CHECK(sample.lower_boundary.value_or("-") == row[12]);
    CHECK((sample.upper_boundary ? std::string_view(*sample.upper_boundary) : std::string_view("-")) == row[13]);
    CHECK((sample.fragment ? std::string_view(sample.fragment->id) : std::string_view("-")) == row[14]);
    CHECK(sample.witness.scoped_digest == row[15]);
    CHECK(sample.digest == row[16]);
    CHECK(sample.exact.has_value() == (row[17] == "1"));
}

exact_value exact(std::string_view value) {
    exact_value coordinate;
    auto numerator = value;
    std::int64_t denominator = 1;
    if (const auto slash = value.find('/'); slash != std::string_view::npos) {
        numerator = value.substr(0, slash);
        denominator = number_of<std::int64_t>(value.substr(slash + 1));
    }
    REQUIRE(exact_value::make(number_of<std::int64_t>(numerator), denominator, coordinate) == exact_status::ok);
    return coordinate;
}

membership_frame_point presentation(const std::array<std::string_view, 5>& row) {
    return {{},
            static_cast<float>(number_of<int>(row[1])),
            static_cast<float>(number_of<int>(row[2])),
            static_cast<float>(number_of<int>(row[3]))};
}

std::shared_ptr<const scoped_scene> acquire(const open_map& map, std::string_view fixture, const scene_scope& window) {
    const auto assets =
        verify_assets(source(*map.lease().picture().root, fixture, "fixtures/map/water-scoped-files.json"));
    REQUIRE(std::holds_alternative<std::shared_ptr<const verified_assets>>(assets));
    const auto captured = scene_generation::capture(map, std::get<std::shared_ptr<const verified_assets>>(assets));
    REQUIRE(std::holds_alternative<std::shared_ptr<const scene_generation>>(captured));
    const auto result = acquire_scene(map, std::get<std::shared_ptr<const scene_generation>>(captured), window);
    REQUIRE(result.scene);
    return result.scene;
}

void samples(const water_query& query, std::span<const std::string> rows) {
    membership_cold_scratch scratch;
    for (std::size_t at = 0; at < rows.size();) {
        const auto parts = columns<5>(rows[at], '\t');
        const auto& input = rows[at];
        CAPTURE(input);
        if (parts[0] == "column") {
            const auto header = columns<5>(rows[at++], '\t');
            const auto actual = query.column(presentation(parts), scratch);
            REQUIRE(actual.size() == number_of<std::size_t>(header[4]));
            for (const auto& member : actual) {
                REQUIRE(at < rows.size());
                const auto& member_input = rows[at++];
                CAPTURE(member_input);
                const auto row = columns<19>(member_input, '\t');
                REQUIRE(row[0] == "interval");
                compare(member, row);
                if (member.status == water_sample_status::wet)
                    CHECK(std::bit_cast<std::uint32_t>(member.point.y) == std::bit_cast<std::uint32_t>(member.lower_y));
            }
        } else {
            const auto row = columns<19>(rows[at++], '\t');
            if (parts[0] == "point") {
                compare(query.sample(presentation(parts), scratch), row);
            } else {
                REQUIRE(parts[0] == "exact");
                const exact_point requested{exact(parts[1]), exact(parts[2]), exact(parts[3])};
                const auto actual = query.sample_exact(requested, scratch);
                compare(actual, row);
                if (const auto& position = actual.exact; position) {
                    CHECK(position->x == requested.x);
                    CHECK(position->y == requested.y);
                    CHECK(position->z == requested.z);
                } else {
                    FAIL("the sample lost its exact point");
                }
            }
        }
    }
}

} // namespace

TEST_CASE("water points and columns keep authored precedence and exact boundaries" *
          doctest::test_suite("map_water_query_seeds")) {
    const auto trace = map_session::lines_of("fixtures/map/water-query.tsv");
    const auto rows = std::span(trace);
    unsigned compared = 0;
    for (std::size_t start = 0; start < rows.size();) {
        const auto header = columns<5>(rows[start++], '\t');
        REQUIRE(header[0] == "query");
        CAPTURE(header[1]);
        CAPTURE(header[2]);
        CAPTURE(header[3]);
        const auto folder = std::filesystem::path("fixtures/map/maps") / header[1];
        const auto map =
            map_trace::opened(header[2] == "tiled" ? open_map::from_folder((folder / "tiled").string())
                                                   : open_map::from_file((folder / "whole.json").string()));
        const auto scene = acquire(*map, header[1], scope);
        const auto& source = scene->product();
        const auto& water = source.annotations().water;
        if (!water) {
            FAIL("the query acquisition has no water");
            return;
        }
        std::vector<water_body> snapshot(water->bodies.begin(), water->bodies.end());
        if (header[3] == "ambiguous" || header[3] == "first-invalid") {
            REQUIRE(!snapshot.empty());
            auto overlap = snapshot.front();
            overlap.id = "z-overlapping";
            snapshot.push_back(overlap);
        }
        if (header[3] == "first-invalid") {
            auto invalid = snapshot.front();
            invalid.id = "z-incomplete";
            invalid.domain.rects = {};
            invalid.domain.rings = {};
            snapshot.insert(snapshot.begin(), invalid);
        }
        const auto media = header[3] == "legacy-no-medium" ? std::span<const water_medium>{} : water->media;
        const auto surfaces = scene->surface_view();
        const membership_cold_view view(surfaces);
        const khaoz::fp::FpScope fp;
        const auto query =
            prepare_water_query(fp, view, {snapshot, media, source.context().water_sources(), source.transforms()});
        CHECK(query.digest() == header[4]);
        auto end = start;
        while (end < rows.size() && !rows[end].starts_with("query\t"))
            ++end;
        samples(query, rows.subspan(start, end - start));
        start = end;
        ++compared;
    }
    CHECK(compared == 10);
}

TEST_CASE("water queries read transformed cave fragments through point and column membership" *
          doctest::test_suite("map_water_query_seeds")) {
    const auto trace = map_session::lines_of("fixtures/map/water-query-shaped.tsv");
    const auto fixtures = map_session::lines_of("fixtures/map/water-scoped-generated.tsv");
    const auto rows = std::span(trace);
    unsigned compared = 0;
    for (std::size_t start = 0; start < rows.size();) {
        const auto header = columns<9>(rows[start++], '\t');
        CAPTURE(header[1]);
        const auto fixture = std::ranges::find_if(fixtures, [&](const std::string& line) {
            if (!line.starts_with("scope\t"))
                return false;
            return columns<21>(line, '\t')[1] == header[1];
        });
        REQUIRE(fixture != fixtures.end());
        const auto metadata = columns<21>(*fixture, '\t');
        const auto map = map_trace::opened(open_map::from_memory(metadata[20]));
        const auto min_x = std::stof(std::string(header[5])), min_z = std::stof(std::string(header[6]));
        const auto max_x = std::stof(std::string(header[7])), max_z = std::stof(std::string(header[8]));
        const scene_scope window{{{}, {min_x, min_z}, {max_x, max_z}, {}, {}, roles, {}, {}},
                                 {min_x, -100., min_z, max_x, 100., max_z},
                                 scene_channels::water};
        const auto scene = acquire(*map, header[1], window);
        const auto& source = scene->product();
        const auto& water = source.annotations().water;
        if (!water) {
            FAIL("the query acquisition has no water");
            return;
        }
        const auto surfaces = scene->surface_view();
        const membership_cold_view view(surfaces);
        const khaoz::fp::FpScope fp;
        const auto query = prepare_water_query(
            fp, view, {water->bodies, water->media, source.context().water_sources(), source.transforms()});
        CHECK(query.digest() == header[4]);
        auto end = start;
        while (end < rows.size() && !rows[end].starts_with("query\t"))
            ++end;
        samples(query, rows.subspan(start, end - start));
        start = end;
        ++compared;
    }
    CHECK(compared == 4);
}
