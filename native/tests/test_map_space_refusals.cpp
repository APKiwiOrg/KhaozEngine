#include "common/fp_scope.hpp"
#include "map_prepared_space_fixture.hpp"
#include "worlddata/map/filled.hpp"
#include "worlddata/map/membership_cold_geometry.hpp"
#include "worlddata/map/membership_cold_query.hpp"
#include "worlddata/map/membership_prism.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <fstream>
#include <limits>
#include <map>
#include <ostream>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;
using ring_corners = std::vector<map::lattice_address>;

/// The rows of the managed driver by case.
std::map<std::string, std::string> managed_rows(const char* file) {
    std::ifstream from(file, std::ios::binary);
    REQUIRE(from.is_open());
    std::map<std::string, std::string> rows;
    std::string line;
    REQUIRE(std::getline(from, line));
    while (std::getline(from, line)) {
        if (line.ends_with('\r'))
            line.pop_back();
        const auto tab = line.find('\t');
        REQUIRE(tab != std::string::npos);
        rows.emplace(line.substr(0, tab), line.substr(tab + 1));
    }
    return rows;
}

template <typename Answer> std::string row_of(const Answer& answer) {
    const auto* failure = std::get_if<map::membership_cold_failure>(&answer);
    return failure == nullptr || !failure->reason() ? "-" : map_space_tests::refusal_row(*failure->reason());
}

std::string domain_row(std::string_view name, std::span<const map::water_rect> rects,
                       const std::vector<ring_corners>& corners) {
    const khaoz::fp::FpScope scope;
    const map::lattice_frame frame{{name.starts_with("far-") ? 3 : 1, 1}, {1, 1}, map::row_direction::positive_z};
    const std::vector<map::water_ring> rings(corners.begin(), corners.end());
    const auto made = map::prepare_prism_rings(scope, {frame, rects, rings}, std::size_t{64} << 20U, true);
    const auto* failure = std::get_if<map::membership_prepare_failure>(&made);
    return failure == nullptr || !failure->reason() ? "-" : map_space_tests::refusal_row(*failure->reason());
}

/// Teeth beside each other whose boxes all overlap although no two edges meet, so only the pair limit ends the sweep.
ring_corners leaning_teeth() {
    constexpr std::int64_t teeth = 3000, lean = 4 * teeth;
    ring_corners ring;
    for (std::int64_t i = 0; i < teeth; ++i) {
        ring.push_back({i, 0, 1});
        ring.push_back({i + lean, lean, 1});
    }
    ring.push_back({3 * lean, -1, 1});
    return ring;
}

void open_scope(map_space_tests::prepared_fixture& fixture) {
    fixture.view.scope.minimum = {-1e6F, -1e6F};
    fixture.view.scope.maximum = {1e6F, 1e6F};
}

template <typename Record> Record& edit(const map::map_effective_view& view, std::string_view id) {
    // NOLINTNEXTLINE(cppcoreguidelines-pro-type-const-cast): the fixture owns the record.
    auto& record = const_cast<map::topology_record&>(*view.record(view.record_witness(id)->reference).record);
    return std::get<Record>(record.value);
}

std::string point_row(const map::map_effective_view& view, map::exact_xz at) {
    const khaoz::fp::FpScope fp;
    map::exact_value height;
    map::exact_value::make(3, 2, height);
    const map::exact_point point{at.x, height, at.z};
    const map::membership_cold_view cold(view);
    const auto answer = map::query_cold_membership(cold, map::cold_presentation(fp, view.scope, point), point);
    const auto& reason = answer.observation.reason();
    return std::to_string(static_cast<int>(answer.observation.status())) + "|" +
           (reason ? map_space_tests::refusal_row(*reason) : "-");
}

} // namespace

TEST_SUITE("map_spaces") {

    TEST_CASE("the refusals of domains and opening demands carry the fields of the managed ones") {
        const auto expected = managed_rows("fixtures/map/space-refusal-fields.tsv");
        std::map<std::string, std::string> rows;
        const ring_corners triangle{{0, 0, 1}, {4, 0, 1}, {0, 4, 1}};
        const map::water_rect square{0, 0, 4, 4};
        constexpr auto far = std::numeric_limits<std::int64_t>::max() / 2;
        const auto domain = [&](std::string name, const std::vector<map::water_rect>& rects,
                                const std::vector<ring_corners>& rings) {
            auto row = domain_row(name, rects, rings);
            rows.emplace(std::move(name), std::move(row));
        };
        domain("empty", {}, {});
        domain("short-ring", {square}, {{{0, 0, 1}, {4, 0, 1}}});
        domain("short-later-ring", {}, {triangle, {{0, 0, 1}}});
        domain("flat-rect", {square, {3, 0, 3, 4}}, {});
        domain("flat-ring", {square}, {triangle, {{0, 0, 1}, {1, 1, 1}, {2, 2, 1}}});
        domain("crossing-ring", {}, {triangle, {{0, 0, 1}, {4, 4, 1}, {4, 0, 1}, {0, 4, 1}}});
        domain("many-pieces", std::vector(map::max_prism_pieces + 1, square), {});
        domain("many-vertices", {}, {ring_corners(map::max_prism_vertices + 1, {0, 0, 1})});
        domain("far-rect", {square, {far, 0, far + 1, 1}}, {});
        domain("far-ring", {square}, {triangle, {{0, 0, 1}, {far, 0, 1}, {0, 4, 1}}});
        domain("many-pairs", {}, {leaning_teeth()});

        const khaoz::fp::FpScope fp;
        constexpr auto endless = std::numeric_limits<float>::infinity();
        for (const auto& [name, lower, upper] :
             {std::tuple{"prism-lower", -endless, 1.0F}, {"prism-upper", 1.0F, endless}, {"prism-flat", 2.0F, 2.0F}}) {
            map_space_tests::prepared_fixture room(6);
            open_scope(room);
            auto& prism = edit<map::prism_domain>(room.view, "room-prism");
            prism.lower_y = lower;
            prism.upper_y = upper;
            const map::exact_point point{room.centres[0].x, {}, room.centres[0].z};
            const map::membership_cold_view cold(room.view);
            const auto answer =
                map::query_cold_membership(cold, map::cold_presentation(fp, room.view.scope, point), point);
            const auto& reason = answer.observation.reason();
            rows.emplace(name, reason ? map_space_tests::refusal_row(*reason) : "-");
        }

        const auto read_of = [](const map::map_effective_view& view, std::string_view surface) {
            auto read = view.reads.size();
            while (read != 0 && view.reads[read - 1].key.surface_id != surface)
                --read;
            REQUIRE(read != 0);
            return read - 1;
        };
        const auto demand = [&](std::string name, const map::map_effective_view& view,
                                std::span<const map::membership_bound_request> of,
                                map::membership_context_limits limits = {64, 4096}) {
            rows.emplace(std::move(name), row_of(map::membership_bound_context::prepare(view, of, limits)));
        };
        const map_space_tests::prepared_fixture fixture(1);
        const auto& view = fixture.view;
        const auto ceiling = read_of(view, "ceiling"), floor = read_of(view, "floor");
        const map::record_ref opening{"opening", view.reads[ceiling].key}, cave{"a-cave", view.reads[floor].key};
        const auto slot = std::get<map::horizontal_opening>(view.record(opening).record->value).slot_cells[0];
        using request = map::membership_bound_request;
        const request good{{ceiling, slot}, opening}, other_patch{{floor, slot}, opening},
            other_cell{{ceiling, slot - 1}, opening}, plain{{floor, slot}, {}};
        demand("later-other-patch", view, std::array{good, other_patch});
        demand("first-other-patch", view, std::array{other_patch});
        demand("later-other-cell", view, std::array{good, other_cell});
        demand("first-other-cell", view, std::array{other_cell});
        demand("no-opening", view, std::array{request{{ceiling, slot}, map::record_ref{"nowhere", opening.anchor}}});
        demand("no-opening-kind", view, std::array{request{{floor, slot}, cave}});
        demand("context-patches", view, std::array{good, plain}, {1, 4096});
        demand("context-faces", view, std::array{good, plain}, {64, 2});
        const auto& patch = view.reads[ceiling].payload->data();
        rows.emplace("present-cell", row_of(map::find_opening_cell(patch, slot - 1)));
        rows.emplace("outside-cell", row_of(map::find_opening_cell(patch, 0)));
        const map_space_tests::prepared_fixture present(1, "present-opening");
        demand("present-opening", present.view, std::array{good});

        const map_space_tests::prepared_fixture crowded(2, "face-limit-plus-one");
        const auto crowd = read_of(crowded.view, "floor");
        std::vector<request> all;
        for (std::int32_t i = 0; i < 1024; ++i)
            if (i % 64 < 40)
                all.push_back({{crowd, i}, {}});
        demand("patch-faces", crowded.view, all, {64, 1'000'000});
        const map_space_tests::prepared_fixture unread(2, "far-unloaded");
        demand("unread-patch", unread.view, std::array{request{{read_of(unread.view, "floor"), 0}, {}}});

        CHECK(rows.size() == expected.size());
        for (const auto& [name, row] : expected) {
            CAPTURE(name);
            CHECK(rows[name] == row);
        }
    }

    TEST_CASE("a point gives the refusal that the managed one gives first") {
        const auto expected = managed_rows("fixtures/map/space-point-refusals.tsv");
        std::map<std::string, std::string> rows;
        enum class top_chain : std::uint8_t { whole, brief, sourced };
        for (const auto& [name, top, patches] : {std::tuple{"source-bad-top", top_chain::brief, 0},
                                                 {"source-good-top", top_chain::whole, 0},
                                                 {"source-second", top_chain::sourced, 1},
                                                 {"source-first-of-two", top_chain::sourced, 0}}) {
            map::space_query_limits limits;
            limits.refinement.emplace().context_patches = patches;
            map_space_tests::prepared_fixture fixture(2, {}, limits);
            open_scope(fixture);
            const auto& bottom = edit<map::boundary_chain>(fixture.view, "bottom");
            auto& chain = edit<map::boundary_chain>(fixture.view, "top");
            const std::array ends{chain.vertices[0], map::chain_vertex{bottom.vertices[1].vertex, 215}};
            if (top == top_chain::brief)
                chain.vertices = ends;
            if (top == top_chain::sourced)
                chain.source_patch = fixture.view.reads[0].key;
            rows.emplace(name, point_row(fixture.view, fixture.portal_points[4]));
        }

        CHECK(rows.size() == expected.size());
        for (const auto& [name, row] : expected) {
            CAPTURE(name);
            CHECK(rows[name] == row);
        }
    }
}
