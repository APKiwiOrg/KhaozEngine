#include "map_prefab_inventory_trace.hpp"
#include "map_terrain_admission.hpp"
#include "worlddata/map/ground_topology.hpp"
#include "worlddata/map/patch_storage.hpp"
#include "worlddata/map/terrain_feather_index.hpp"
#include "worlddata/map/terrain_seam.hpp"
#include "worlddata/map/terrain_sheets.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <array>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <memory_resource>
#include <ostream>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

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

class boundary_memory final : public std::pmr::memory_resource {
  public:
    [[nodiscard]] std::size_t live_bytes() const noexcept { return live_; }

  private:
    void* do_allocate(std::size_t bytes, std::size_t alignment) override {
        auto* block = std::pmr::new_delete_resource()->allocate(bytes, alignment);
        live_ += bytes;
        return block;
    }

    void do_deallocate(void* block, std::size_t bytes, std::size_t alignment) override {
        live_ -= bytes;
        std::pmr::new_delete_resource()->deallocate(block, bytes, alignment);
    }

    [[nodiscard]] bool do_is_equal(const std::pmr::memory_resource& other) const noexcept override {
        return this == &other;
    }

    std::size_t live_ = 0;
};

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

void sweep_outline_allowances(const khaoz::fp::FpScope& scope, const map_effective_view& view,
                              std::span<const terrain_coverage_view> coverage, std::uint64_t peak,
                              std::string_view expected, std::pmr::memory_resource& memory) {
    const auto check = [&](std::uint64_t bytes) {
        CAPTURE(bytes);
        const auto scene = map_terrain_trace::admission({.bytes = bytes});
        try {
            auto admission = scene.begin();
            const auto result = build_terrain_outlines(scope, view, coverage, admission, memory);
            CHECK(bytes == peak);
            CHECK(outline_rows(result) == expected);
        } catch (const refusal_error& error) {
            CHECK(bytes < peak);
            CHECK(error.detail.reason == refusal_reason::work_capacity_exceeded);
            CHECK(error.detail.budget().view() == "MaxPreparedBytes");
            CHECK(error.detail.limit() == static_cast<std::int64_t>(bytes));
            CHECK(error.detail.actual_count() > error.detail.limit());
            CHECK(error.detail.actual_count() <= static_cast<std::int64_t>(peak));
        }
        CHECK(scene.counts().transient_bytes == 0);
        CHECK(scene.counts().retained_bytes == 0);
    };
    REQUIRE(peak > 0);
    for (std::uint64_t bytes = 0; bytes < peak; bytes += 8)
        check(bytes);
    check(peak - 1);
    check(peak);
}

void compare(std::span<const std::string_view, 8> row) {
    const auto size = integer<std::int64_t>(row[0]);
    const auto kind = integer<int>(row[1]);
    const auto allowance = integer<std::uint64_t>(row[row[4] == "OK" ? 5 : 2]);
    const auto other = kind < 2 || kind == 6 || kind == 7 ? std::string_view("a") : std::string_view("b");
    const patch_key_view first{"a", 0, 0}, second{other, 1, 0};
    const auto left_base = patch(first, 63, false), right_base = patch(second, 0, kind == 4);
    auto left_view = left_base.data(), right_view = right_base.data();
    const std::array left_splits{edge_subdivision{0, 0, static_cast<std::uint8_t>(cell_edge::east), 2}};
    const std::array right_splits{edge_subdivision{0, 0, static_cast<std::uint8_t>(cell_edge::west), 2}};
    auto left_cell = left_view.cells.front();
    left_cell.flags = cell_no_draw;
    const std::array bad_cells{left_cell};
    if (kind == 9) {
        left_view.edge_subdivisions = left_splits;
        right_view.edge_subdivisions = right_splits;
    }
    if (kind == 10)
        left_view.cells = bad_cells;
    const auto left = patch_storage::retain_view(left_view), right = patch_storage::retain_view(right_view);
    const std::array surfaces{effective_surface{{"a", imported_metre_centimetre}, {}, {}},
                              effective_surface{{other, imported_metre_centimetre}, {}, {}}};
    const std::array reads{space_patch_read{left.data().key, surface_patch_status::present, &left, {}},
                           space_patch_read{right.data().key, surface_patch_status::present, &right, {}}};
    const lattice_vertex a{"a", {64, 0, 1}}, b{"a", {64, 1, 1}};
    const lattice_vertex c{other, a.address}, d{other, b.address};
    const lattice_vertex wrong{"wrong", b.address};
    const std::array pairs{vertex_pair{a, c}, vertex_pair{kind == 3 ? a : kind == 8 ? wrong : b, d}};
    const lattice_vertex middle{"a", {128, 1, 2}}, paired_middle{other, middle.address};
    const std::array split_pairs{pairs.front(), vertex_pair{middle, paired_middle}, pairs.back()};
    const surface_seam seam{{first, kind == 11 ? middle : a, b},
                            {second, c, d},
                            kind == 9 || kind == 11 || kind == 12 ? std::span<const vertex_pair>(split_pairs)
                                                                  : std::span<const vertex_pair>(pairs)};
    const topology_record record{"join", seam};
    const std::array records{space_record_read{{record.id, first}, {}}};
    const std::array index{space_indexed_record{first, &record}};
    map_effective_view view{};
    view.reads = reads;
    view.surfaces = std::span{surfaces}.first(other == "a" ? 1 : 2);
    const bool has_seam = (kind >= 2 && kind <= 4) || kind >= 8;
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
        const auto peak = scene.counts().peak_bytes;
        const auto expected = row[7] == "-" ? std::string_view{} : row[7];
        CHECK(peak <= allowance);
        CHECK(outline_rows(result) == expected);
        if (kind >= 9)
            sweep_outline_allowances(scope, view, cover, peak, expected, memory);
    } catch (const refusal_error& error) {
        REQUIRE(row[4] == "Limit");
        CHECK(error.detail.reason == refusal_reason::work_capacity_exceeded);
        CHECK(error.detail.budget().view() == row[5]);
        CHECK(error.detail.limit() == integer<std::int64_t>(row[7]));
    }
}
} // namespace

TEST_CASE("terrain sheets and outlines match managed seam findings, order and limits" *
          doctest::test_suite("map_terrain_outlines") *
          doctest::description("https://github.com/APKiwiOrg/KhaozEngine/issues/2439")) {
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
    CHECK(count == 45);
}

TEST_CASE("additional seams reuse their checked source patches" * doctest::test_suite("map_terrain_outlines")) {
    const patch_key_view west_key{"a", 0, 0}, east_key{"b", 1, 0};
    const auto west_patch = patch(west_key, 63, false), east_patch = patch(east_key, 0, false);
    const std::array surfaces{effective_surface{{"a", imported_metre_centimetre}, {}, {}},
                              effective_surface{{"b", imported_metre_centimetre}, {}, {}}};
    const std::array reads{space_patch_read{west_key, surface_patch_status::present, &west_patch, {}},
                           space_patch_read{east_key, surface_patch_status::present, &east_patch, {}}};
    const lattice_vertex a{"a", {64, 0, 1}}, b{"a", {64, 1, 1}}, c{"b", a.address}, d{"b", b.address};
    const std::array pairs{vertex_pair{a, c}, vertex_pair{b, d}};
    const surface_seam seam{{west_key, a, b}, {east_key, c, d}, pairs};
    const std::array records{topology_record{"a", seam}, topology_record{"b", seam}, topology_record{"c", seam},
                             topology_record{"d", seam}};
    std::array<space_record_read, records.size()> witnesses{};
    std::array<space_indexed_record, records.size()> index{};
    for (std::size_t i = 0; i < records.size(); ++i) {
        witnesses[i] = {{records[i].id, west_key}, {}};
        index[i] = {west_key, &records[i]};
    }

    const auto point = [](std::int64_t x, std::int64_t z) -> exact_point {
        return {exact(x), exact(125, 100), exact(z)};
    };
    const std::array west{point(63, 0), point(64, 0), point(64, -1), point(63, -1)};
    const std::array east{point(64, 0), point(65, 0), point(65, -1), point(64, -1)};
    const std::array cover{
        terrain_coverage_view{{"a", west_key, 63, 0, 0, boundary_side::front}, {10, 11, true, true}, west},
        terrain_coverage_view{{"b", east_key, 0, 0, 0, boundary_side::front}, {11, 0, false, false}, east}};
    const khaoz::fp::FpScope scope;
    for (const auto count : {std::size_t{2}, std::size_t{4}}) {
        CAPTURE(count);
        map_effective_view view{};
        view.surfaces = surfaces;
        view.reads = reads;
        view.records = std::span(witnesses).first(count);
        view.record_index = std::span(index).first(count);
        const auto scene = map_terrain_trace::admission();
        auto admission = scene.begin();
        const auto before = terrain_boundary_walks();
        const auto sheets = connect_terrain_sheets(scope, view, cover, admission, *std::pmr::get_default_resource());
        CHECK(sheets.representative({"a", west_key}) == sheets.representative({"b", east_key}));
        CHECK(terrain_boundary_walks() - before == 2);
    }

    const auto at = [](std::int64_t x, std::int64_t z) -> exact_point {
        return {exact(x), exact(125, 100), exact(z, 8)};
    };
    const std::array long_piece{at(64, -8), at(64, 0), at(63, -4)};
    const std::array middle_piece{at(64, -6), at(64, -5), at(62, -6)};
    const std::array late_piece{at(64, -3), at(64, -1), at(65, -2)};
    const patch_key_view mid_key{"a", 2, 0}, last_key{"a", 3, 0};
    const std::array same_owner{terrain_coverage_view{{"a", west_key, 0, 0, 0, boundary_side::front}, {}, long_piece},
                                terrain_coverage_view{{"a", mid_key, 0, 0, 0, boundary_side::front}, {}, middle_piece},
                                terrain_coverage_view{{"a", last_key, 0, 0, 0, boundary_side::front}, {}, late_piece}};
    const auto other_scene = map_terrain_trace::admission();
    auto shared = other_scene.begin();
    auto& memory = *std::pmr::get_default_resource();
    const auto owner_sheets = connect_terrain_sheets(scope, {}, same_owner, shared, memory);
    CHECK(owner_sheets.representative({"a", west_key}) == owner_sheets.representative({"a", last_key}));

    auto same_sheet = same_owner;
    same_sheet[1].face.patch = west_key;
    same_sheet[2].face.owner = "b";
    same_sheet[2].face.patch = east_key;
    map_effective_view joined_view{};
    joined_view.surfaces = surfaces;
    joined_view.reads = reads;
    joined_view.records = std::span(witnesses).first(1);
    joined_view.record_index = std::span(index).first(1);
    const auto seam_sheets = connect_terrain_sheets(scope, joined_view, same_sheet, shared, memory);
    CHECK(seam_sheets.representative({"a", west_key}) == seam_sheets.representative({"b", east_key}));

    auto different_roles = surfaces;
    different_roles.back().ground.role = static_cast<std::uint8_t>(surface_role::ceiling);
    map_effective_view view{};
    view.surfaces = different_roles;
    view.reads = reads;
    view.records = std::span(witnesses).first(1);
    view.record_index = std::span(index).first(1);
    const auto scene = map_terrain_trace::admission();
    auto admission = scene.begin();
    const auto separate = connect_terrain_sheets(scope, view, cover, admission, *std::pmr::get_default_resource());
    CHECK(separate.representative({"a", west_key}) != separate.representative({"b", east_key}));
}

TEST_CASE("overlapping seam source lifetimes keep metadata for one checked patch each" *
          doctest::test_suite("map_terrain_outlines")) {
    const std::vector<std::int32_t> heights(std::size_t{65} * 65, 125);
    const std::vector<surface_cell> cells(std::size_t{64} * 64, {1, 0, 0, 0, 0, 1});
    std::array<std::uint64_t, 64> west_presence{};
    std::array<std::uint64_t, 64> east_presence{};
    west_presence.front() = std::uint64_t{1} << 63U;
    east_presence.front() = 1;
    const std::array west_splits{edge_subdivision{63, 0, static_cast<std::uint8_t>(cell_edge::east), 2}};
    const std::array east_splits{edge_subdivision{0, 0, static_cast<std::uint8_t>(cell_edge::west), 2}};
    const patch_key_view west_key{"a", 0, 0}, east_key{"b", 1, 0}, third_key{"c", 2, 0};
    const auto west =
        patch_storage::retain_view({west_key, {0, 0, 64, 64}, heights, cells, west_presence, {}, west_splits, {}});
    const auto east =
        patch_storage::retain_view({east_key, {0, 0, 64, 64}, heights, cells, east_presence, {}, east_splits, {}});
    const auto third =
        patch_storage::retain_view({third_key, {0, 0, 64, 64}, heights, cells, east_presence, {}, east_splits, {}});
    const std::array surfaces{effective_surface{{"a", imported_metre_centimetre}, {}, {}},
                              effective_surface{{"b", imported_metre_centimetre}, {}, {}},
                              effective_surface{{"c", imported_metre_centimetre}, {}, {}}};
    const std::array reads{space_patch_read{west_key, surface_patch_status::present, &west, {}},
                           space_patch_read{east_key, surface_patch_status::present, &east, {}},
                           space_patch_read{third_key, surface_patch_status::present, &third, {}}};
    map_effective_view view{};
    view.surfaces = surfaces;
    view.reads = reads;
    const lattice_vertex a{"a", {64, 0, 1}}, b{"a", {64, 1, 1}}, c{"b", a.address}, d{"b", b.address};
    const lattice_vertex midway{"a", {128, 1, 2}}, matching{"b", midway.address};
    const std::array pairs{vertex_pair{a, c}, vertex_pair{midway, matching}, vertex_pair{b, d}};
    const surface_seam seam{{west_key, a, b}, {east_key, c, d}, pairs};
    const khaoz::fp::FpScope scope;
    boundary_memory memory;
    {
        terrain_seam_sources sources(view, memory);
        const auto before = terrain_boundary_walks();
        CHECK(validate_terrain_seam(scope, sources, "first", seam, memory));
        REQUIRE(sources.read(scope, third_key) != nullptr);
        CHECK(validate_terrain_seam(scope, sources, "last", seam, memory));
        CHECK(terrain_boundary_walks() - before == 3);
        constexpr std::size_t metadata_bound = 3U * 4U * 64U * 64U + 4096U;
        CHECK(memory.live_bytes() <= metadata_bound);

        auto plain = west.data();
        plain.edge_subdivisions = {};
        const auto plain_west = patch_storage::retain_view(plain);
        auto different = reads;
        different.front().payload = &plain_west;
        view.reads = different;
        terrain_seam_sources check(view, memory);
        const std::array endpoints{pairs.front(), pairs.back()};
        const surface_seam incomplete{seam.first, seam.second, endpoints};
        std::pmr::vector<refusal> findings(&memory);
        CHECK_FALSE(validate_terrain_seam(scope, check, "incomplete", incomplete, memory, &findings));
        REQUIRE(findings.size() == 1);
        CHECK(findings.front().reason == refusal_reason::geometry_vertex_sequence_invalid);
        CHECK(findings.front().surface_id().view() == "b");
        CHECK(findings.front().expected_count() == 3);

        const lattice_vertex corner{"a", {63, 0, 1}}, south{"a", {63, 1, 1}};
        const std::array adjacent_pairs{vertex_pair{corner, corner}, vertex_pair{a, south}};
        const surface_seam adjacent{{west_key, corner, a}, {west_key, corner, south}, adjacent_pairs};
        findings.clear();
        CHECK_FALSE(validate_terrain_seam(scope, check, "adjacent", adjacent, memory, &findings));
        REQUIRE(findings.size() == 1);
        CHECK(findings.front().reason == refusal_reason::surface_seam_position_mismatch);
        CHECK(findings.front().index() == 1);
    }
    CHECK(memory.live_bytes() == 0);
}

TEST_CASE("seam pair lookup work is independent of edge divisions" * doctest::test_suite("map_terrain_outlines")) {
    const khaoz::fp::FpScope scope;
    auto& memory = *std::pmr::get_default_resource();
    static constexpr patch_key_view first{"a", 0, 0}, second{"b", 1, 0};
    const auto west_base = patch(first, 63, false), east_base = patch(second, 0, false);
    static constexpr std::array surfaces{effective_surface{{"a", imported_metre_centimetre}, {}, {}},
                                         effective_surface{{"b", imported_metre_centimetre}, {}, {}}};
    static constexpr lattice_vertex a{"a", {64, 0, 1}}, b{"a", {64, 1, 1}};
    static constexpr lattice_vertex c{"b", a.address}, d{"b", b.address};
    static constexpr lattice_vertex middle{"a", {128, 1, 2}}, paired{"b", middle.address};
    static constexpr std::array endpoints{vertex_pair{a, c}, vertex_pair{b, d}};
    static constexpr std::array pairs{endpoints.front(), vertex_pair{middle, paired}, endpoints.back()};
    static constexpr std::array<std::uint64_t, 1> absent{0};

    const auto lookup_work = [&](std::int32_t divisions) {
        auto west_data = west_base.data(), east_data = east_base.data();
        const std::array west_split{edge_subdivision{0, 0, static_cast<std::uint8_t>(cell_edge::east), divisions}};
        const std::array east_split{edge_subdivision{0, 0, static_cast<std::uint8_t>(cell_edge::west), divisions}};
        if (divisions == 0) {
            west_data.presence = absent;
            east_data.presence = absent;
        } else {
            west_data.edge_subdivisions = west_split;
            east_data.edge_subdivisions = east_split;
        }
        const auto west = patch_storage::retain_view(west_data), east = patch_storage::retain_view(east_data);
        const std::array reads{space_patch_read{first, surface_patch_status::present, &west, {}},
                               space_patch_read{second, surface_patch_status::present, &east, {}}};
        map_effective_view view{};
        view.surfaces = surfaces;
        view.reads = reads;
        const surface_seam seam{{first, a, b},
                                {second, c, d},
                                divisions == 0 ? std::span<const vertex_pair>(endpoints)
                                               : std::span<const vertex_pair>(pairs)};
        std::pmr::vector<refusal> findings(&memory);
        const auto before = terrain_boundary_lookup_steps();
        const bool valid = validate_terrain_seam(scope, view, "seam", seam, memory, &findings);
        const auto checks = terrain_boundary_lookup_steps() - before;
        CHECK(valid == (divisions != 64));
        if (divisions == 64) {
            REQUIRE(findings.size() == 1);
            CHECK(findings.front().reason == refusal_reason::geometry_vertex_sequence_invalid);
            CHECK(findings.front().expected_count() == 65);
        }
        return checks;
    };
    CHECK(lookup_work(0) == 4);
    const auto sparse = lookup_work(2);
    CHECK(sparse > 4);
    CHECK(lookup_work(64) == sparse);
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
    CHECK_FALSE(terrain_feather_index::create(scope, edges, terrain_feather_index::selection_header_bytes, memory));
    const auto outside = wide_xz::from({exact(static_cast<std::int64_t>(std::uint64_t{1} << 41U)), {}});
    CHECK_FALSE(index->candidates(scope, outside));
}
