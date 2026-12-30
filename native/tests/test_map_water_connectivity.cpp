#include "worlddata/map/water_aperture.hpp"
#include "worlddata/map/water_connectivity.hpp"
#include "worlddata/map/water_containment.hpp"

#include "common/fp_scope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <fstream>
#include <memory_resource>
#include <optional>
#include <ostream>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

namespace {

using namespace khaoz::worlddata::map;

void add_cover(std::ostream& rows, std::string_view name, const khaoz::fp::FpScope& scope,
               const map_effective_view& view, ground_frame frame, record_ref cover, exact_value level) {
    static constexpr std::array rects{water_rect{0, 0, 1, 1}};
    const std::array covers{cover};
    water_work_meter meter({});
    auto built = compile_water_domain(scope, {frame.lattice, rects, {}}, nullptr, meter.pairs(),
                                      *std::pmr::new_delete_resource());
    auto& domain = std::get<water_domain_shape>(built);
    water_footprints declared(view);
    std::optional<water_connectivity> graph;
    std::optional<water_footprint_result> data;
    const water_containment_geometry geometry{
        [&](std::string_view space) -> const water_footprint_result& {
            return data.emplace(std::get<water_footprint_result>(declared.of(space, domain.extent, meter)));
        },
        {},
    };
    water_containment_report checked;
    check_water_containment(scope, view, {"basin", covers, level}, domain, declared, geometry, graph, meter.pairs(),
                            checked);
    rows << name << '\t' << checked.complete << '\t';
    if (checked.findings.empty())
        rows << '-';
    for (std::size_t i = 0; i < checked.findings.size(); ++i) {
        if (i != 0)
            rows << ',';
        rows << static_cast<unsigned>(checked.findings[i].finding.detail.reason);
    }
    rows << '\t' << meter.work().footprint_cells << '\t' << meter.work().pair_checks << '\n';
}

struct input_case {
    bool alias = false;
    bool unavailable = false;
    bool cave = false;
    bool order = false;
    std::optional<record_ref> cover = {};
};

void add(std::ostream& rows, std::string_view name, std::int32_t cm, input_case input = {}) {
    static constexpr ground_frame frame{{{1, 1}, {1, 100}, row_direction::positive_z}};
    static constexpr patch_key_view floor{"floor", 0, 0};
    static constexpr record_ref sea{"sea", floor};
    static constexpr record_ref sink{"sink", floor};
    static constexpr record_ref sea_alias{"sea-alias", floor};
    static constexpr record_ref lower{"lower", floor};
    static constexpr lattice_vertex a{"floor", {0, 0, 1}};
    static constexpr lattice_vertex b{"floor", {1, 0, 1}};
    static constexpr std::array vertices{chain_vertex{a, -100}, chain_vertex{b, -50}};
    static constexpr std::array interval{a, b};
    static constexpr std::array<std::int32_t, 1> slots{0};
    static constexpr std::array roles{surface_role::support_floor, surface_role::ceiling, surface_role::paint_override};

    std::vector records{
        topology_record{"aperture", cave_portal{input.alias ? sea_alias : sea, sink, interval, lower, {}}},
        topology_record{"lower", boundary_chain{chain_kind::authored, {}, vertices}},
        topology_record{"sea", space_record{space_kind::exterior, {}, {}, {}, {}, {}, {}}},
        topology_record{"sea-alias", space_record{space_kind::exterior, {}, sea, {}, {}, {}, {}}},
        topology_record{
            "sea-footprint",
            space_footprint{
                sea, floor, slots, {bound_kind::support_floor, "floor", {}}, {bound_kind::open_top, {}, {}}}},
        topology_record{"sink",
                        space_record{input.cave ? space_kind::cave : space_kind::exterior, {}, {}, {}, {}, {}, {}}},
    };
    const patch_key_view later{"floor", 1, 0};
    if (input.order) {
        records.front() = {"z-aperture", cave_portal{sea, sink, interval, {"lost-z", floor}, {}}};
        records.push_back({"a-aperture", cave_portal{sea, sink, interval, {"lost-a", later}, {}}});
        std::ranges::sort(records, [](const auto& left, const auto& right) {
            if (left.id == "a-aperture" || right.id == "a-aperture")
                return left.id != "a-aperture" && right.id == "a-aperture";
            return ordinal_compare(left.id, right.id) < 0;
        });
    }
    const std::array reads{space_patch_read{floor, surface_patch_status::present, nullptr, {}},
                           space_patch_read{later, surface_patch_status::present, nullptr, {}}};
    const std::array surfaces{effective_surface{ground_surface{"floor", frame}, {}, {}}};
    const std::array<std::string_view, 2> covered{"sea", "sink"};
    std::vector<space_indexed_record> indexed;
    std::vector<space_record_read> witness;
    indexed.reserve(records.size());
    witness.reserve(records.size());
    for (const auto& record : records) {
        if (input.unavailable && record.id == "lower")
            continue;
        const auto anchor = record.id == "a-aperture" ? later : floor;
        indexed.push_back({anchor, &record});
        witness.push_back({{record.id, anchor}, {}});
    }
    map_effective_view view{};
    view.scope.roles = roles;
    view.scope.maximum = {1.F, 1.F};
    view.lists_every_surface = true;
    view.surfaces = surfaces;
    view.reads = reads;
    view.record_index = indexed;
    view.records = witness;
    view.witness.complete = true;

    const khaoz::fp::FpScope scope;
    water_connectivity graph(view);
    exact_value level;
    REQUIRE(exact_value::make(cm, 100, level) == exact_status::ok);
    if (const auto& cover = input.cover; cover) {
        add_cover(rows, name, scope, view, frame, *cover, level);
        return;
    }
    const auto result = graph.join("basin", level, covered, [&](const water_aperture& aperture) {
        return compile_water_aperture(scope, view, aperture);
    });
    rows << name << '\t' << result.connected << '\t';
    if (const auto& unknown = result.unknown; unknown)
        rows << static_cast<unsigned>(unknown->finding.detail.reason);
    else
        rows << '-';
    rows << '\t';
    if (result.invalid.empty())
        rows << '-';
    for (std::size_t i = 0; i < result.invalid.size(); ++i) {
        if (i != 0)
            rows << ',';
        rows << static_cast<unsigned>(result.invalid[i].finding.detail.reason);
    }
    rows << '\t' << result.unknown.has_value() << '\t' << result.patches.size() << '\t' << result.relations.size()
         << '\t';
    if (const auto& unknown = result.unknown; unknown)
        rows << unknown->detail;
    else if (!result.invalid.empty())
        rows << result.invalid.front().detail;
    else
        rows << '-';
    rows << '\n';
}

std::string trace() {
    std::ostringstream rows;
    add(rows, "lower-than-level", -99);
    add(rows, "at-level", -100);
    add(rows, "alias-owner", -99, {.alias = true});
    add(rows, "missing-aperture", -99, {.unavailable = true});
    add(rows, "open-cave-top", -99, {.cave = true});
    add(rows, "first-aperture-by-id", -99, {.order = true});
    constexpr patch_key_view floor{"floor", 0, 0};
    add(rows, "covered-floor", -99, {.cover = record_ref{"sea", floor}});
    add(rows, "covered-no-floor", -99, {.cover = record_ref{"sink", floor}});
    add(rows, "covered-alias", -99, {.cover = record_ref{"sea-alias", floor}});
    add(rows, "covered-other-kind", -99, {.cover = record_ref{"sea-footprint", floor}});
    add(rows, "covered-missing", -99, {.cover = record_ref{"lost", floor}});
    add(rows, "covered-unloaded", -99, {.cover = record_ref{"lost", {"floor", 5, 0}}});
    return rows.str();
}

} // namespace

TEST_SUITE("map_water_connectivity") {
    TEST_CASE("water aperture connectivity keeps the exact floor and first unavailable fact") {
        std::ifstream fixture("fixtures/map/water-connectivity.tsv");
        REQUIRE(fixture.is_open());
        std::istringstream actual(trace());
        for (std::string expected; std::getline(fixture, expected);) {
            if (expected.ends_with('\r'))
                expected.pop_back();
            CAPTURE(expected.substr(0, expected.find('\t')));
            std::string row;
            REQUIRE(static_cast<bool>(std::getline(actual, row)));
            CHECK(row == expected);
        }
        CHECK(actual.peek() == std::char_traits<char>::eof());
    }
}
