#include "map_prefab_inventory_trace.hpp"
#include "map_session_folder.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/scene_acquisition.hpp"
#include "worlddata/map/water_column.hpp"
#include "worlddata/map/water_query_prepare.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <charconv>
#include <limits>
#include <ostream>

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

void trace_query(const khaoz::fp::FpScope& fp, const membership_cold_view& view, water_query_input input,
                 scene_acquisition_limits limits, std::span<const std::string> rows, std::string_view expected_digest,
                 const std::array<std::string_view, 6>& receipt) {
    limits.demand.prepared_bytes = number_of<std::int64_t>(receipt[5]);
    scene_acquisition_admission admission(limits);
    input.admission = &admission;
    {
        const auto prepared = prepare_water_query(fp, view, input);
        if (const auto* failure = std::get_if<refusal>(&prepared)) {
            FAIL("query refused for " << failure->budget().view() << " at " << failure->entity_id().view() << " with "
                                      << failure->actual_count() << " against " << failure->limit());
            return;
        }
        const auto& query = std::get<water_query>(prepared);
        CHECK(query.digest() == expected_digest);
        CHECK(admission.counts().transient_bytes == 0);
        CHECK(admission.counts().retained_bytes == query.retained_bytes());
        CHECK(query.retained_bytes() <= number_of<std::uint64_t>(receipt[3]));
        if (receipt[2] == "indexed-first-invalid")
            CHECK(query.retained_bytes() == 964);
        CHECK(admission.peak_transient_bytes() <= number_of<std::uint64_t>(receipt[4]));
        CHECK(query.inventory() <= query.retained_bytes() + query.excluded_inventory());
        samples(query, rows);
    }
    CHECK(admission.counts().transient_bytes == 0);
    CHECK(admission.counts().retained_bytes == 0);
}

} // namespace

TEST_CASE("water points and columns keep authored precedence and exact boundaries" *
          doctest::test_suite("map_water_query_seeds")) {
    const auto trace = map_session::lines_of("fixtures/map/water-query.tsv");
    const auto receipts = map_session::lines_of("fixtures/map/water-query-receipts.tsv");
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
        std::array<std::string, 12> indexed_ids;
        std::array<water_rect, 12> indexed_bounds{};
        if (header[3] == "indexed-first-invalid") {
            REQUIRE(!snapshot.empty());
            const auto original = snapshot.front();
            snapshot.clear();
            snapshot.reserve(indexed_ids.size() + 2);
            for (std::size_t i = 0; i < indexed_ids.size(); ++i) {
                const auto west = 16 + static_cast<std::int64_t>(i);
                indexed_ids[i] = "far-" + std::to_string(i);
                indexed_bounds[i] = {west, 0, west + 1, 1};
                auto separated = original;
                separated.id = indexed_ids[i];
                separated.domain.rects = std::span(indexed_bounds).subspan(i, 1);
                separated.domain.rings = {};
                snapshot.push_back(separated);
            }
            auto invalid = original;
            invalid.id = "z-incomplete";
            invalid.domain.rects = {};
            invalid.domain.rings = {};
            snapshot.insert(snapshot.begin() + 6, invalid);
            snapshot.push_back(original);
        }
        const auto media = header[3] == "legacy-no-medium" ? std::span<const water_medium>{} : water->media;
        const auto surfaces = scene->surface_view();
        const membership_cold_view view(surfaces);
        const khaoz::fp::FpScope fp;
        const water_query_input inputs{snapshot, media, source.context().water_sources(), source.transforms()};
        auto end = start;
        while (end < rows.size() && !rows[end].starts_with("query\t"))
            ++end;
        REQUIRE(compared < receipts.size());
        const auto receipt = columns<6>(receipts[compared], '\t');
        CHECK(receipt[0] == header[1]);
        CHECK(receipt[1] == header[2]);
        CHECK(receipt[2] == header[3]);
        trace_query(fp, view, inputs, scene->limits(), rows.subspan(start, end - start), header[4], receipt);
        start = end;
        ++compared;
    }
    CHECK(compared == 12);
}

TEST_CASE("water queries read transformed cave fragments through point and column membership" *
          doctest::test_suite("map_water_query_seeds")) {
    const auto trace = map_session::lines_of("fixtures/map/water-query-shaped.tsv");
    const auto receipts = map_session::lines_of("fixtures/map/water-query-shaped-receipts.tsv");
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
        const water_query_input inputs{water->bodies, water->media, source.context().water_sources(),
                                       source.transforms()};
        auto end = start;
        while (end < rows.size() && !rows[end].starts_with("query\t"))
            ++end;
        REQUIRE(compared < receipts.size());
        const auto receipt = columns<6>(receipts[compared], '\t');
        CHECK(receipt[0] == header[1]);
        CHECK(receipt[1] == header[2]);
        CHECK(receipt[2] == header[3]);
        trace_query(fp, view, inputs, scene->limits(), rows.subspan(start, end - start), header[4], receipt);
        start = end;
        ++compared;
    }
    CHECK(compared == 4);
}

TEST_CASE("water samples carry typed membership and body failures" * doctest::test_suite("map_water_query_findings")) {
    const khaoz::fp::FpScope fp;
    membership_cold_scratch scratch;
    SUBCASE("query failures precede later matching bodies") {
        static constexpr patch_key_view floor{"floor", 0, 0};
        static constexpr ground_frame frame{{{1, 1}, {1, 100}, row_direction::positive_z}};
        static constexpr std::array heights{-200, -200, -200, -200};
        static constexpr std::array cells{surface_cell{1, 0, 0, 0, 0, 0}};
        static constexpr std::array<std::uint64_t, 1> presence{1};
        static constexpr std::array<std::int32_t, 1> slots{0};
        static constexpr std::array covers{record_ref{"pond", floor}};
        static constexpr std::array declarations{
            topology_record{"footprint", space_footprint{covers.front(),
                                                         floor,
                                                         slots,
                                                         {bound_kind::support_floor, "floor", {}},
                                                         {bound_kind::open_top, {}, {}}}},
            topology_record{"pond", space_record{space_kind::exterior, {}, {}, {}, {}, {}, {}}}};
        static constexpr std::array witnesses{space_record_read{{"footprint", floor}, {}},
                                              space_record_read{{"pond", floor}, {}}};
        const std::string digest(64, 'a');
        const auto patch =
            patch_storage::retain_view({floor, {0, 0, 1, 1}, heights, cells, presence, {}, {}, declarations});
        const std::array reads{space_patch_read{floor, surface_patch_status::present, &patch, digest}};
        const std::array surfaces{effective_surface{ground_surface{"floor", frame}, {}, {}, {}, digest}};
        map_effective_view coverage{};
        coverage.scope.roles = roles;
        coverage.scope.maximum = {1.F, 1.F};
        coverage.lists_every_surface = true;
        coverage.has_effective_context = true;
        coverage.surfaces = surfaces;
        coverage.reads = reads;
        coverage.records = witnesses;
        coverage.witness.complete = true;
        const membership_cold_view view(coverage);
        static constexpr std::array media{water_medium{"water", 0.75F}};
        static constexpr std::array good{water_rect{0, 0, 1, 1}}, outside{water_rect{-1, 0, 1, 1}};
        static constexpr std::array transforms{standalone_transform{"WaterBody", "bad", {0, 0, 0, 0, 1}, {}}};
        const auto reference = map_session::lines_of("fixtures/map/water-query-order.tsv");
        REQUIRE(reference.size() == 2);
        for (std::size_t index = 0; index < reference.size(); ++index) {
            const auto row = columns<2>(reference[index], '\t');
            const bool posed = index == 1;
            std::vector<std::string> names;
            names.reserve(24);
            std::vector<water_body> bodies;
            bodies.reserve(25);
            bodies.push_back({"bad",
                              posed ? 1.F : std::numeric_limits<float>::denorm_min(),
                              "water",
                              "",
                              {frame.lattice, posed ? std::span(outside) : std::span(good), {}},
                              covers,
                              {}});
            for (std::size_t rank = 0; rank < 24; ++rank) {
                names.push_back("ready-" + std::to_string(rank));
                bodies.push_back({names.back(), 1.F, "water", "", {frame.lattice, good, {}}, covers, {}});
            }
            const auto prepared =
                prepare_water_query(fp, view, {bodies, media, {}, std::span(transforms).first(posed ? 1U : 0U)});
            REQUIRE(std::holds_alternative<water_query>(prepared));
            const auto sample =
                std::get<water_query>(prepared).sample_exact({exact("1/2"), exact("-1"), exact("1/2")}, scratch);
            CAPTURE(row[0]);
            CHECK(name(sample.status) == row[1]);
        }
    }
    SUBCASE("the earliest kept owner wins when two owners overlap the candidate") {
        const auto part = [](std::string_view owner, std::array<std::int64_t, 2> heights) {
            const auto lower = exact(std::to_string(heights[0]));
            const auto upper = exact(std::to_string(heights[1]));
            return membership_occupied_part{owner, owner, lower, upper, {}, {}, {}, {}, false};
        };
        const std::array rows{part("a", {10, 20}), part("b", {0, 5}), part("c", {0, 20})};
        const auto result = water_column_parts(rows);
        REQUIRE(std::holds_alternative<water_column_overlap>(result));
        const auto& owners = std::get<water_column_overlap>(result).owners;
        CHECK(owners[0] == "a");
        CHECK(owners[1] == "c");
    }
    SUBCASE("a merged interval retains the outer floor and ceiling identities") {
        const auto zero = exact("0");
        const auto five = exact("5");
        const auto ten = exact("10");
        const std::array rows{
            membership_occupied_part{
                "room", "room", exact("1"), ten, {"inner-floor", {}, {}}, {"outer-ceiling", {}, {}}, {}, {}, false},
            membership_occupied_part{
                "room", "room", zero, five, {"outer-floor", {}, {}}, {"inner-ceiling", {}, {}}, {}, {}, false},
        };
        const auto result = water_column_parts(rows);
        REQUIRE(std::holds_alternative<std::vector<membership_occupied_part>>(result));
        const auto& parts = std::get<std::vector<membership_occupied_part>>(result);
        REQUIRE(parts.size() == 1);
        CHECK(parts[0].lower == zero);
        CHECK(parts[0].upper == ten);
        CHECK(parts[0].floor.owner == "outer-floor");
        CHECK(parts[0].ceiling.owner == "outer-ceiling");
    }
    SUBCASE("portal bands replace the covered height and supply the cut boundaries") {
        const auto two = exact("2");
        const auto four = exact("4");
        const auto eight = exact("8");
        std::array rows{
            membership_occupied_part{"room", "room", {}, eight, {"floor", {}, {}}, {"roof", {}, {}}, {}, {}, false},
            membership_occupied_part{"door", "door", two, four, {"sill", {}, {}}, {"lintel", {}, {}}, {}, {}, true},
        };
        const auto finite = water_column_parts(rows);
        REQUIRE(std::holds_alternative<std::vector<membership_occupied_part>>(finite));
        const auto& parts = std::get<std::vector<membership_occupied_part>>(finite);
        REQUIRE(parts.size() == 3);
        CHECK(parts[0].upper == two);
        CHECK(parts[0].ceiling.owner == "sill");
        CHECK(parts[1].portal);
        CHECK(parts[2].lower == four);
        CHECK(parts[2].floor.owner == "lintel");

        rows[1].upper.reset();
        const auto open = water_column_parts(rows);
        REQUIRE(std::holds_alternative<std::vector<membership_occupied_part>>(open));
        const auto& open_parts = std::get<std::vector<membership_occupied_part>>(open);
        REQUIRE(open_parts.size() == 2);
        CHECK(open_parts[0].upper == two);
        CHECK(open_parts[1].portal);
        CHECK_FALSE(open_parts[1].upper.has_value());
    }
    SUBCASE("exact water samples keep the resolution refusal and the dry fragment") {
        static constexpr patch_key_view floor{"floor", 0, 0};
        static constexpr ground_frame frame{{{1, 1}, {1, 1'073'741'789}, row_direction::positive_z}};
        static constexpr std::int32_t almost_one = 1'073'741'788;
        static constexpr std::array heights{almost_one, almost_one, almost_one, almost_one, almost_one, almost_one};
        static constexpr surface_cell solid{1, 0, 0, 0, 0, 0};
        static constexpr std::array cells{solid, solid};
        static constexpr std::array<std::uint64_t, 1> presence{3};
        static constexpr std::array<std::int32_t, 1> left{0}, right{1};
        static constexpr std::array pond{record_ref{"pond", floor}}, bay{record_ref{"bay", floor}};
        static constexpr bound_ref lower{bound_kind::support_floor, "floor", {}};
        static constexpr bound_ref upper{bound_kind::open_top, {}, {}};
        static constexpr std::array records{
            topology_record{"bay", space_record{space_kind::exterior, {}, {}, {}, {}, {}, {}}},
            topology_record{"bay-footprint", space_footprint{bay.front(), floor, right, lower, upper}},
            topology_record{"pond", space_record{space_kind::exterior, {}, {}, {}, {}, {}, {}}},
            topology_record{"pond-footprint", space_footprint{pond.front(), floor, left, lower, upper}},
        };
        static constexpr std::array witnesses{
            space_record_read{record_ref{"bay", floor}, {}},
            space_record_read{record_ref{"bay-footprint", floor}, {}},
            space_record_read{record_ref{"pond", floor}, {}},
            space_record_read{record_ref{"pond-footprint", floor}, {}},
        };
        const std::string digest(64, 'a');
        const auto patch = patch_storage::retain_view({floor, {0, 0, 2, 1}, heights, cells, presence, {}, {}, records});
        const std::array reads{space_patch_read{floor, surface_patch_status::present, &patch, digest}};
        const std::array surfaces{effective_surface{ground_surface{"floor", frame}, {}, {}, {}, digest}};
        map_effective_view coverage{};
        coverage.scope.roles = roles;
        coverage.scope.maximum = {2.F, 1.F};
        coverage.lists_every_surface = true;
        coverage.has_effective_context = true;
        coverage.surfaces = surfaces;
        coverage.reads = reads;
        coverage.records = witnesses;
        coverage.witness.complete = true;
        const membership_cold_view view(coverage);
        static constexpr std::array media{water_medium{"water", 0.75F}};
        static constexpr std::array pond_rect{water_rect{0, 0, 1, 1}}, bay_rect{water_rect{1, 0, 2, 1}};
        const std::array thin_body{water_body{"thin", 1.F, "water", "", {frame.lattice, pond_rect, {}}, pond, {}}};
        const auto thin = prepare_water_query(fp, view, {thin_body, media});
        REQUIRE(std::holds_alternative<water_query>(thin));
        const auto half = exact("1/2");
        CHECK(std::get<water_query>(thin).sample_exact({half, exact("1073741788/1073741789"), half}, scratch).status ==
              water_sample_status::not_representable);

        const std::array other_body{water_body{"other", 2.F, "water", "", {frame.lattice, bay_rect, {}}, bay, {}}};
        static constexpr std::array transforms{standalone_transform{"WaterBody", "other", {0, 0, 0, 0, 1}, {}}};
        const auto dry = prepare_water_query(fp, view, {other_body, media, {}, transforms});
        REQUIRE(std::holds_alternative<water_query>(dry));
        const auto sample = std::get<water_query>(dry).sample_exact({half, exact("3/2"), half}, scratch);
        CHECK(sample.status == water_sample_status::dry);
        if (const auto& fragment = sample.fragment; fragment)
            CHECK(fragment->space == "pond");
        else
            FAIL("the uncovered dry part lost its occupied fragment");
    }
    SUBCASE("ambiguous occupied point") {
        static constexpr patch_key_view floor{"floor", 0, 0};
        static constexpr ground_frame frame{{{1, 1}, {1, 100}, row_direction::positive_z}};
        static constexpr std::array<std::int32_t, 4> heights{-200, -200, -200, -200};
        static constexpr std::array<surface_cell, 1> cells{{{1, 0, 0, 0, 0, 0}}};
        static constexpr std::array<std::uint64_t, 1> presence{1};
        static constexpr std::array<std::int32_t, 1> slots{0};
        static constexpr bound_ref lower{bound_kind::support_floor, "floor", {}};
        static constexpr bound_ref upper{bound_kind::open_top, {}, {}};
        static constexpr std::array records{
            topology_record{"bay-footprint", space_footprint{{"bay", floor}, floor, slots, lower, upper}},
            topology_record{"pond-footprint", space_footprint{{"pond", floor}, floor, slots, lower, upper}},
            topology_record{"bay", space_record{space_kind::exterior, {}, {}, {}, {}, {}, {}}},
            topology_record{"pond", space_record{space_kind::exterior, {}, {}, {}, {}, {}, {}}},
        };
        const std::string digest(64, 'a');
        const auto patch = patch_storage::retain_view({floor, {0, 0, 1, 1}, heights, cells, presence, {}, {}, records});
        const std::array reads{space_patch_read{floor, surface_patch_status::present, &patch, digest}};
        const std::array surfaces{effective_surface{ground_surface{"floor", frame}, {}, {}, {}, digest}};
        std::vector<space_record_read> found;
        found.reserve(records.size());
        for (const auto& record : records)
            found.push_back({{record.id, floor}, {}});
        map_effective_view coverage{};
        coverage.scope.roles = roles;
        coverage.scope.maximum = {1.F, 1.F};
        coverage.lists_every_surface = true;
        coverage.surfaces = surfaces;
        coverage.reads = reads;
        coverage.records = found;
        coverage.witness.complete = true;
        const membership_cold_view view(coverage);
        const auto query = prepare_water_query(fp, view, {});
        REQUIRE(std::holds_alternative<water_query>(query));
        const auto answer = std::get<water_query>(query).sample({{}, 0.25F, -1.F, 0.25F}, scratch);
        CHECK(answer.status == water_sample_status::ambiguous);
        if (const auto& failure = answer.finding; failure) {
            CHECK(failure->detail.reason == refusal_reason::space_occupied_overlap);
            if (const auto& ids = failure->detail.space_ids(); ids)
                CHECK(*ids == std::vector<std::string>{"bay", "pond"});
            else
                FAIL("the overlap lost its occupied owners");
        } else {
            FAIL("the ambiguous point lost its membership finding");
        }
        const auto column = std::get<water_query>(query).column({{}, 0.25F, -1.F, 0.25F}, scratch);
        REQUIRE(column.size() == 1);
        CHECK(column.front().status == water_sample_status::ambiguous);
        CHECK(column.front().overlap_owners == answer.overlap_owners);
        if (const auto& failure = column.front().finding; failure)
            CHECK(failure->detail.reason == refusal_reason::space_occupied_overlap);
        else
            FAIL("the ambiguous column lost its membership finding");
    }
    SUBCASE("body level outside the exact representation") {
        const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/river/whole.json"));
        const auto scene = acquire(*map, "river", scope);
        const auto& water = scene->product().annotations().water;
        if (!water || water->bodies.empty()) {
            FAIL("the river fixture must supply a water body");
            return;
        }
        auto body = water->bodies.front();
        body.surface_y = std::numeric_limits<float>::denorm_min();
        const auto coverage = scene->surface_view();
        const membership_cold_view view(coverage);
        const auto prepared = prepare_water_query(fp, view, {std::span(&body, 1), water->media});
        REQUIRE(std::holds_alternative<water_query>(prepared));
        const auto answer = std::get<water_query>(prepared).sample({{}, 0.25F, -1.F, 0.25F}, scratch);
        CHECK(answer.status == water_sample_status::not_representable);
        if (const auto& failure = answer.finding; failure) {
            CHECK(failure->detail.reason == refusal_reason::geometry_not_representable);
            CHECK(failure->detail.entity_id().view() == body.id);
            CHECK(failure->detail.field_path().view() == "SurfaceY");
        } else {
            FAIL("the unrepresentable body lost its finding");
        }
    }
    SUBCASE("a legacy surface tied with its ceiling stays closed") {
        const auto map = map_trace::opened(open_map::from_file("fixtures/map/maps/stacked/whole.json"));
        const auto scene = acquire(*map, "stacked", scope);
        const auto& water = scene->product().annotations().water;
        if (!water) {
            FAIL("the stacked fixture must supply water");
            return;
        }
        const auto flooded = std::ranges::find(water->bodies, std::string_view{"flooded"}, &water_body::id);
        REQUIRE(flooded != water->bodies.end());
        auto body = *flooded;
        body.surface_y = -25.F;
        const auto coverage = scene->surface_view();
        const membership_cold_view view(coverage);
        const auto query = prepare_water_query(fp, view, {std::span(&body, 1), water->media});
        REQUIRE(std::holds_alternative<water_query>(query));
        const auto sample = std::get<water_query>(query).sample({{}, 7.F, -30.F, -2.F}, scratch);
        CHECK(sample.status == water_sample_status::wet);
        CHECK(sample.upper_y == body.surface_y);
        CHECK_FALSE(sample.free);
        CHECK(sample.upper_boundary == "flood-roof");
    }
    SUBCASE("the effective body's geometry is missing") {
        const auto rows = map_session::lines_of("fixtures/map/water-scoped-generated.tsv");
        const auto found = std::ranges::find_if(
            rows, [](const std::string& row) { return row.starts_with("scope\tpacked-turned-cave\t"); });
        REQUIRE(found != rows.end());
        const auto data = columns<21>(*found, '\t');
        const auto map = map_trace::opened(open_map::from_memory(data[20]));
        const scene_scope window{{{}, {-2.F, -18.F}, {18.F, 2.F}, {}, {}, roles, {}, {}},
                                 {-2, -100., -18, 18, 100., 2},
                                 scene_channels::water};
        const auto scene = acquire(*map, "packed-turned-cave", window);
        const auto& product = scene->product();
        const auto& water = product.annotations().water;
        if (!water) {
            FAIL("the turned cave fixture must supply water");
            return;
        }
        auto coverage = scene->surface_view();
        std::vector<space_patch_read> reads(coverage.reads.begin(), coverage.reads.end());
        auto missing =
            std::ranges::find_if(reads, [](const auto& row) { return row.key.surface_id == "a/flooded-ceiling"; });
        REQUIRE(missing != reads.end());
        missing->status = surface_patch_status::missing;
        missing->payload = nullptr;
        coverage.reads = reads;
        coverage.status = space_acquire_status::incomplete;
        const membership_cold_view view(coverage);
        const auto query = prepare_water_query(
            fp, view, {water->bodies, water->media, product.context().water_sources(), product.transforms()});
        REQUIRE(std::holds_alternative<water_query>(query));
        const exact_point point{exact("6204493/524288"), exact("-5164237/131072"), exact("-11896413/2097152")};
        const auto answer = std::get<water_query>(query).sample_exact(point, scratch);
        CHECK(answer.status == water_sample_status::missing_geometry);
        if (const auto& failure = answer.finding; failure) {
            CHECK(failure->detail.entity_id().view() == "a/lake");
            CHECK(failure->detail.reason == refusal_reason::acquisition_incomplete);
            CHECK(failure->detail.has(refusal_field::entity_id));
        } else {
            FAIL("the incomplete body lost its finding");
        }

        const scene_scope narrow{{{}, {11.F, -7.F}, {13.F, -5.F}, {}, {}, roles, {}, {}},
                                 {11., -100., -7., 13., 100., -5.},
                                 scene_channels::water};
        const auto partial = acquire(*map, "packed-turned-cave", narrow);
        const auto& selected = partial->product();
        const auto& partial_water = selected.annotations().water;
        if (!partial_water) {
            FAIL("the partial cave fixture must supply water");
            return;
        }
        const auto partial_surface = partial->surface_view();
        const membership_cold_view partial_view(partial_surface);
        const auto partial_query = prepare_water_query(
            fp, partial_view,
            {partial_water->bodies, partial_water->media, selected.context().water_sources(), selected.transforms()});
        REQUIRE(std::holds_alternative<water_query>(partial_query));
        const auto reference = map_session::lines_of("fixtures/map/water-query-refusals.tsv");
        REQUIRE(reference.size() == 4);
        const auto query_receipt = columns<2>(reference.front(), '	');
        CHECK(query_receipt[0] == "query");
        CHECK(std::get<water_query>(partial_query).digest() == query_receipt[1]);

        const auto compare_refusal = [&](const water_body_result& actual, std::size_t rank, std::string_view name) {
            const auto expected = columns<7>(reference[rank], '	');
            CHECK(expected[0] == name);
            REQUIRE(std::holds_alternative<water_body_geometry>(actual));
            const auto& body = std::get<water_body_geometry>(actual);
            CHECK(water_body_status_name(body.status) == expected[1]);
            CHECK(body.digest == expected[2]);
            CHECK(std::bit_cast<std::uint32_t>(body.level) == bits(expected[3]));
            CHECK(body.work.footprint_cells == number_of<std::int32_t>(expected[4]));
            CHECK(body.work.bound_slots == number_of<std::int32_t>(expected[5]));
            CHECK(body.work.bound_cells == number_of<std::int32_t>(expected[6]));
        };

        const auto published = std::ranges::find(partial_water->bodies, std::string_view{"a/lake"}, &water_body::id);
        const auto local = std::ranges::find(selected.context().water_sources(), std::string_view{"a/lake"},
                                             [](const auto* body) { return body->id; });
        const auto transform = std::ranges::find(selected.transforms(), std::string_view{"a/lake"},
                                                 [](const auto& row) { return row.owner_id; });
        REQUIRE(published != partial_water->bodies.end());
        REQUIRE(local != selected.context().water_sources().end());
        REQUIRE(transform != selected.transforms().end());
        const resource_pose pose(transform->pose);
        const water_body_input input{**local, partial_water->media, &pose};
        compare_refusal(compile_water_body(fp, partial_surface, input, {}, std::nullopt, &*published), 1,
                        "outside-window");
        compare_refusal(compile_water_body(fp, partial_surface, input, {.pieces = 0}, std::nullopt, &*published), 2,
                        "body-piece-limit");
        compare_refusal(compile_water_body(fp, scene->surface_view(), input, {.reads = {.source_faces_per_bound = 0}},
                                           std::nullopt, &*published),
                        3, "source-face-limit");
    }
}

TEST_CASE("a query byte refusal in the second body releases the prepared draft" *
          doctest::test_suite("map_water_query_admission_seeds")) {
    const auto rows = map_session::lines_of("fixtures/map/water-scoped-generated.tsv");
    const auto shape = std::ranges::find_if(
        rows, [](const std::string& row) { return row.starts_with("scope\tpacked-turned-cave\t"); });
    REQUIRE(shape != rows.end());
    const auto metadata = columns<21>(*shape, '\t');
    const auto map = map_trace::opened(open_map::from_memory(metadata[20]));
    const scene_scope window{
        {{}, {-2.F, -18.F}, {18.F, 2.F}, {}, {}, roles, {}, {}}, {-2, -100., -18, 18, 100., 2}, scene_channels::water};
    const auto scene = acquire(*map, "packed-turned-cave", window);
    const auto& product = scene->product();
    const auto& water = product.annotations().water;
    if (!water) {
        FAIL("the captured cave has no water bodies");
        return;
    }

    const auto published = std::ranges::find(water->bodies, std::string_view{"a/lake"}, &water_body::id);
    REQUIRE(published != water->bodies.end());
    const auto local = product.context().water_sources();
    const auto authored = std::ranges::find(local, std::string_view{"a/lake"}, &water_body::id);
    REQUIRE(authored != local.end());
    const auto pose = std::ranges::find_if(product.transforms(), [](const standalone_transform& row) {
        return row.kind == "WaterBody" && row.owner_id == "a/lake";
    });
    REQUIRE(pose != product.transforms().end());

    std::array bodies{*published, *published};
    std::array definitions{**authored, **authored};
    std::array transforms{*pose, *pose};
    constexpr auto second_id = std::string_view{"z/lake-pressure"};
    bodies[1].id = definitions[1].id = transforms[1].owner_id = second_id;
    const std::array<const water_body*, 2> local_bodies{&definitions[0], &definitions[1]};
    const auto surfaces = scene->surface_view();
    const membership_cold_view view(surfaces);
    const khaoz::fp::FpScope fp;
    auto limits = scene->limits();
    scene_acquisition_admission one(limits);
    water_query_input request{std::span(bodies).first(1), water->media, local_bodies, transforms, &limits, &one};
    {
        const auto answer = prepare_water_query(fp, view, request);
        REQUIRE(std::holds_alternative<water_query>(answer));
        REQUIRE(one.counts().retained_bytes > 0);
    }
    CHECK(one.counts().retained_bytes == 0);
    limits.demand.prepared_bytes = static_cast<std::int64_t>(one.counts().peak_bytes);
    scene_acquisition_admission constrained(limits);
    request.bodies = bodies;
    request.admission = &constrained;
    const auto answer = prepare_water_query(fp, view, request);
    REQUIRE(std::holds_alternative<refusal>(answer));
    const auto& failure = std::get<refusal>(answer);
    CHECK(failure.reason == refusal_reason::work_capacity_exceeded);
    CHECK(failure.budget().view() == "MaxPreparedBytes");
    CHECK(failure.entity_id().view() == second_id);
    CHECK(failure.actual_count() > failure.limit());
    CHECK(constrained.counts().transient_bytes == 0);
    CHECK(constrained.counts().retained_bytes == 0);
}
