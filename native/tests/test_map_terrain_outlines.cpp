#include "map_prefab_inventory_trace.hpp"
#include "map_terrain_admission.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/terrain_feather_index.hpp"
#include "worlddata/map/terrain_seam.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstdint>
#include <fstream>
#include <memory_resource>
#include <ostream>
#include <sstream>
#include <string>
#include <string_view>
#include <variant>

namespace {
using namespace map_prefab_inventory_trace;

template <typename T> T integer(std::string_view text) {
    T value{};
    REQUIRE(parse_integer(text, value));
    return value;
}

surface_patch patch(patch_key_view key, unsigned cell_x, bool higher) {
    const auto heights = higher ? "4QAAAOEAAADhAAAA4QAAAA==" : "fQAAAH0AAAB9AAAAfQAAAA==";
    std::ostringstream json;
    json
        << R"({"key":{"surfaceId":")" << key.surface_id << R"(","slotX":")" << key.slot_x << R"(","slotZ":")"
        << key.slot_z << R"("},"cellMinX":)" << cell_x << R"(,"cellMinZ":0,"width":1,"depth":1,"heights":")" << heights
        << R"(","cells":"CgAAAAAAAAA=","presence":"AQAAAAAAAAA=","cornerDependencies":[],"edgeSubdivisions":[],"records":[]})";
    auto decoded = decode_surface_patch(json.str(), key);
    REQUIRE(std::holds_alternative<surface_patch>(decoded));
    return std::get<surface_patch>(std::move(decoded));
}

exact_value exact(std::int64_t n, std::int64_t d = 1) {
    exact_value value;
    REQUIRE(exact_value::make(n, d, value) == exact_status::ok);
    return value;
}

void put(std::ostream& out, exact_value number) { out << number.numerator() << '/' << number.denominator(); }

void put(std::ostream& out, exact_xz point) {
    put(out, point.x);
    out << ',';
    put(out, point.z);
}

std::string outline_rows(const terrain_outlines& result) {
    std::ostringstream out;
    bool more = false;
    for (const auto& binding : result.bindings) {
        if (more)
            out << '|';
        more = true;
        out << binding.key.sheet.owner << ':' << binding.key.material << ':';
        bool edge_more = false;
        for (const auto& edge : result.edges[binding.outline]) {
            if (edge_more)
                out << ';';
            edge_more = true;
            put(out, edge.a);
            out << '>';
            put(out, edge.b);
        }
    }
    return out.str();
}

void describe_finding(std::ostream& out, const refusal& finding) {
    const auto text = [](std::string_view value) { return value.empty() ? std::string_view("-") : value; };
    const auto patch = [&](refusal_field field, const refusal_key& key) {
        if (finding.has(field))
            out << key.surface_id.view() << '/' << key.slot_x << '/' << key.slot_z;
        else
            out << '-';
    };
    out << static_cast<unsigned>(finding.reason) << ';' << text(finding.surface_id().view()) << ';'
        << text(finding.other_surface_id().view()) << ';';
    patch(refusal_field::patch, finding.patch());
    out << ';';
    patch(refusal_field::expected_patch, finding.expected_patch());
    out << ';' << text(finding.record_id().view()) << ';' << text(finding.related_record_id().view()) << ';'
        << text(finding.space_id().view()) << ';';
    if (finding.has(refusal_field::address)) {
        const auto address = finding.address();
        out << address.x << '/' << address.z << '/' << address.denominator;
    } else
        out << '-';
    out << ';';
    if (finding.has(refusal_field::index))
        out << finding.index();
    out << ';' << finding.field_path().view() << ';';
    if (finding.has(refusal_field::actual_count))
        out << finding.actual_count();
    out << ';';
    if (finding.has(refusal_field::expected_count))
        out << finding.expected_count();
    out << ';';
    if (finding.has(refusal_field::cell_x))
        out << finding.cell_x();
    out << ';';
    if (finding.has(refusal_field::cell_z))
        out << finding.cell_z();
}

void compare_corners(std::string_view expected) {
    const patch_key_view dependent{"a", 0, 0}, owner{"b", 1, 0}, missing{"b", 2, 0};
    const auto source = patch(dependent, 63, false), other = patch(owner, 0, true);
    const std::array<corner_dependency, 2> dependencies{{{0, 0, missing, {128, 0, 1}}, {1, 0, owner, {65, 0, 1}}}};
    auto data = source.data();
    data.corner_dependencies = dependencies;
    const auto patched = patch_storage::retain_view(data);
    const std::array surfaces{effective_surface{{"a", imported_metre_centimetre}, {}, {}},
                              effective_surface{{"b", imported_metre_centimetre}, {}, {}}};
    const std::array reads{space_patch_read{dependent, surface_patch_status::present, &patched, {}},
                           space_patch_read{owner, surface_patch_status::present, &other, {}}};
    map_effective_view view{};
    view.surfaces = surfaces;
    view.reads = reads;
    const khaoz::fp::FpScope scope;
    auto& memory = *std::pmr::get_default_resource();
    std::pmr::vector<refusal> findings(&memory);
    validate_terrain_corner_dependencies(scope, view, patched, findings, memory);
    std::ostringstream rows;
    bool next = false;
    for (const auto& finding : findings) {
        if (next)
            rows << '|';
        next = true;
        describe_finding(rows, finding);
    }
    CHECK(rows.str() == expected);
}

void compare(std::span<const std::string_view, 8> row) {
    const auto size = integer<std::int64_t>(row[0]);
    const auto kind = integer<int>(row[1]);
    const auto allowance = integer<std::uint64_t>(row[row[4] == "OK" ? 5 : 2]);
    const auto other = kind < 2 || kind == 6 || kind == 7 ? std::string_view("a") : std::string_view("b");
    const patch_key_view first{"a", 0, 0}, second{other, 1, 0};
    const auto left = patch(first, 63, false), right = patch(second, 0, kind == 4);
    const std::array surfaces{effective_surface{{"a", imported_metre_centimetre}, {}, {}},
                              effective_surface{{other, imported_metre_centimetre}, {}, {}}};
    const std::array reads{space_patch_read{left.data().key, surface_patch_status::present, &left, {}},
                           space_patch_read{right.data().key, surface_patch_status::present, &right, {}}};
    const lattice_vertex a{"a", {64, 0, 1}}, b{"a", {64, 1, 1}};
    const lattice_vertex c{other, a.address}, d{other, b.address};
    const lattice_vertex wrong{"wrong", b.address};
    const std::array pairs{vertex_pair{a, c}, vertex_pair{kind == 3 ? a : kind == 8 ? wrong : b, d}};
    const surface_seam seam{{first, a, b}, {second, c, d}, pairs};
    const topology_record record{"join", seam};
    const std::array records{space_record_read{{record.id, first}, {}}};
    const std::array index{space_indexed_record{first, &record}};
    map_effective_view view{};
    view.reads = reads;
    view.surfaces = std::span{surfaces}.first(other == "a" ? 1 : 2);
    const bool has_seam = (kind >= 2 && kind <= 4) || kind == 8;
    if (has_seam) {
        view.records = records;
        view.record_index = std::span{index};
    }

    const auto point = [](std::int64_t x, std::int64_t z, std::int64_t y) -> exact_point {
        return {exact(x), exact(y, 100), exact(z)};
    };
    const auto east_y = kind == 4 ? 225 : 125;
    const auto offset = kind == 6 ? -1 : 0;
    const std::array west{point(63 - size, 0, 125), point(64, 0, 125), point(64, -1, 125), point(63 - size, -1, 125)};
    const std::array east{point(64, offset, east_y), point(65 + size, offset, east_y),
                          point(65 + size, offset - 1, east_y), point(64, offset - 1, east_y)};
    const auto material = static_cast<std::uint16_t>(kind == 1 ? 12 : 11);
    const std::array cover{
        terrain_coverage_view{{"a", first, 63, 0, 0, boundary_side::front}, {10, 11, true, kind != 7}, west},
        terrain_coverage_view{{other, second, 0, 0, 0, boundary_side::front}, {material, 0, false, false}, east}};
    const khaoz::fp::FpScope scope;
    auto& memory = *std::pmr::get_default_resource();
    if (has_seam) {
        std::pmr::vector<refusal> findings(&memory);
        const bool valid = validate_terrain_seam(scope, view, "join", seam, memory, &findings);
        CHECK(valid == row[3].empty());
        std::ostringstream codes;
        bool next = false;
        for (const auto& finding : findings) {
            if (next)
                codes << '|';
            next = true;
            describe_finding(codes, finding);
        }
        CHECK(codes.str() == row[3]);
    }
    const auto scene = map_terrain_trace::admission({.bytes = allowance});
    auto admission = scene.begin();
    try {
        const auto result = build_terrain_outlines(scope, view, cover, admission, memory);
        CHECK(row[4] == "OK");
        CHECK(scene.counts().peak_bytes <= allowance);
        CHECK(outline_rows(result) == (row[7] == "-" ? std::string_view{} : row[7]));
    } catch (const refusal_error& error) {
        REQUIRE(row[4] == "Limit");
        CHECK(error.detail.reason == refusal_reason::work_capacity_exceeded);
        CHECK(error.detail.budget().view() == row[5]);
        CHECK(error.detail.limit() == integer<std::int64_t>(row[7]));
    }
}
} // namespace

TEST_CASE("terrain sheets and outlines match managed seam findings, order and limits" *
          doctest::test_suite("map_terrain_outlines")) {
    std::ifstream fixture("fixtures/map/terrain-outlines.tsv");
    REQUIRE(fixture.good());
    std::size_t count = 0;
    for (std::string line; std::getline(fixture, line); ++count) {
        if (line.ends_with('\r'))
            line.pop_back();
        CAPTURE(line);
        const auto row = columns<8>(line, '\t');
        if (row[0] == "Corners")
            compare_corners(row[3]);
        else
            compare(row);
    }
    CHECK(count == 41);
}

TEST_CASE("feather cells retain all edges that can affect an in-range sample" *
          doctest::test_suite("map_terrain_outlines")) {
    const khaoz::fp::FpScope scope;
    const auto point = [](std::int64_t x, std::int64_t z) -> exact_xz { return {exact(x, 4), exact(z, 4)}; };
    const std::array edges{
        terrain_outline_edge{point(-1, 0), point(-1, 4)}, terrain_outline_edge{point(1, 0), point(4, 0)},
        terrain_outline_edge{point(1, 4), point(4, 4)}, terrain_outline_edge{point(4, 0), point(4, 4)},
        terrain_outline_edge{point(40, 40), point(40, 41)}};
    auto& memory = *std::pmr::get_default_resource();
    const auto index = terrain_feather_index::create(scope, edges, 1ULL << 16U, memory);
    if (!index) {
        FAIL("feather cells fit the available index storage");
        return;
    }
    const auto sample = index->candidates(scope, wide_xz::from(point(0, 0)));
    if (!sample) {
        FAIL("the feather query point is inside the index coordinate range");
        return;
    }
    REQUIRE(std::ranges::any_of(*sample, [](const auto& cell) { return cell.edge == 0; }));
    CHECK(std::ranges::none_of(*sample, [](const auto& cell) { return cell.edge == 4; }));
    CHECK_FALSE(terrain_feather_index::create(scope, edges, index->bytes() - 1, memory));
    const auto outside = wide_xz::from({exact(static_cast<std::int64_t>(std::uint64_t{1} << 41U)), {}});
    CHECK_FALSE(index->candidates(scope, outside));
}
