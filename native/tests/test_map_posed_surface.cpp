#include "map_ground_trace.hpp"

#include "common/fp_scope.hpp"
#include "worlddata/map/posed_surface.hpp"
#include "worlddata/map/space_effective_view.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cstdint>
#include <exception>
#include <fstream>
#include <numbers>
#include <ostream>
#include <string>
#include <string_view>

namespace map = khaoz::worlddata::map;
namespace fp = khaoz::fp;

namespace {

using namespace map_ground_tests;

struct stopped final : std::exception {
    explicit stopped(int status, map::refusal_text source = {}) noexcept : kind(status), operation(source) {}

    int kind;
    map::refusal_text operation;
};

template <typename T> T take(map::lattice_result<T> result) {
    if (const auto* error = std::get_if<map::refusal>(&result))
        throw stopped{static_cast<int>(error->reason), error->operation()};
    if (const auto* status = std::get_if<map::exact_status>(&result)) {
        REQUIRE(*status == map::exact_status::overflow);
        throw stopped{-1};
    }
    return std::get<T>(std::move(result));
}

map::exact_value ratio(std::int64_t n, std::int64_t d = 1) {
    map::exact_value value;
    REQUIRE(map::exact_value::make(n, d, value) == map::exact_status::ok);
    return value;
}

map::exact_value shifted(map::exact_value value, map::exact_value delta) {
    map::exact_value result;
    REQUIRE(value.add(delta, result) == map::exact_status::ok);
    return result;
}

map::exact_xz midpoint(map::exact_xz a, map::exact_xz b) {
    const auto mean = [](map::exact_value left, map::exact_value right) {
        map::exact_value result;
        REQUIRE(shifted(left, right).divide_by_positive(2, result) == map::exact_status::ok);
        return result;
    };
    return {mean(a.x, b.x), mean(a.z, b.z)};
}

void add(words& into, map::exact_xz point) {
    into.add(point.x);
    into.add(point.z);
}

void add(words& into, const map::surface_cells& cells) {
    into.add(cells.count);
    for (const auto& cell : cells.data()) {
        into.add(cell.x);
        into.add(cell.z);
    }
}

void record_patch(words& into, const map::ground_shape_view& shape) {
    into.add(shape.anchor.x);
    into.add(shape.anchor.y);
    into.add(shape.anchor.z);
    into.add(shape.exact.size());
    for (std::size_t i = 0; i < shape.exact.size(); ++i) {
        const auto& vertex = shape.exact[i];
        into.add(vertex.x);
        into.add(vertex.y);
        into.add(vertex.z);
        into.add(shape.offsets[i]);
    }
    into.add(shape.faces.size());
    for (const auto& face : shape.faces)
        into.add(face.normal);
}

void record_legacy(const fp::FpScope& scope, words& into, const map::validated_ground& patch,
                   const map::resource_pose& pose, int slot, map::exact_xz point) {
    auto answer = map::posed_legacy_height(scope, patch, pose, slot, point);
    if (const auto* error = std::get_if<map::refusal>(&answer)) {
        into.add(static_cast<int>(error->reason));
        into.text(error->surface_id().view());
        const auto key = patch.patch().key;
        const auto& reported = error->patch();
        into.add(reported.surface_id.view() == key.surface_id && reported.slot_x == key.slot_x &&
                 reported.slot_z == key.slot_z);
        into.add(error->has(map::refusal_field::slot_cell) ? error->slot_cell() : -1);
    } else {
        const auto result = take(std::move(answer));
        into.add(0);
        into.add(result);
    }
}

void record_span(const fp::FpScope& scope, words& into, const map::ground_shape_view& local,
                 const map::posed_patch& placed, const map::resource_pose& pose) {
    const auto& world = placed.data();
    const auto& face = world.faces.front();
    const auto& a = world.exact[face.a];
    const auto& b = world.exact[face.b];
    const auto point = midpoint({a.x, a.z}, {b.x, b.z});
    const auto height = take(map::surface_span_height(scope, local, &pose, face.slot_cell, point, 7));
    into.add(height.has_value());
    if (height)
        into.add(*height);
}

int record(const fp::FpScope& scope, words& into, const compiled_case& ground, const map::resource_pose& pose,
           int index) {
    if (const auto* error = ground.error())
        throw stopped{static_cast<int>(error->reason), error->operation()};
    const auto& local = ground.shape()->data();
    const auto placed = take(map::transform_patch(scope, local, &pose));
    const auto& world = placed ? placed->data() : local;
    record_patch(into, world);

    const auto& patch = ground.patch.data();
    const auto start = patch.rectangle.min_z * 64 + patch.rectangle.min_x;
    const auto end =
        (patch.rectangle.min_z + patch.rectangle.depth - 1) * 64 + patch.rectangle.min_x + patch.rectangle.width - 1;
    const auto surface = ground.input.surface();
    const auto validated = map::validate_ground(surface, ground.patch);
    if (const auto* error = std::get_if<map::refusal>(&validated))
        throw stopped{static_cast<int>(error->reason), error->operation()};
    const auto& valid = std::get<map::validated_ground>(validated);
    const std::array read{map::space_patch_read{patch.key, map::surface_patch_status::present, &ground.patch, {}}};
    map::map_effective_view reads{};
    reads.reads = read;
    const map::map_effective_view unread{};

    for (const bool first : {true, false}) {
        const int slot = first ? start : end;
        const auto polygon = take(map::surface_cell_polygon(scope, surface.frame, &pose, patch.key, slot));
        for (const auto& corner : polygon)
            add(into, corner);
        const auto point = midpoint(polygon[0], polygon[2]);
        const auto turned = map::turn_back(scope, surface.frame, pose.transform(), point);
        into.add(std::bit_cast<std::uint64_t>(turned.x));
        into.add(std::bit_cast<std::uint64_t>(turned.z));
        into.add(map::turned_cell_proof(scope, surface.frame, pose.transform(), turned));
        const map::exact_xz minimum{shifted(point.x, ratio(-1, 8)), shifted(point.z, ratio(-1, 8))};
        const map::exact_xz maximum{shifted(point.x, ratio(1, 8)), shifted(point.z, ratio(1, 8))};
        const auto range = take(map::surface_cell_range(scope, surface.frame, &pose, minimum, maximum));
        into.add(range.min_x);
        into.add(range.min_z);
        into.add(range.max_x);
        into.add(range.max_z);
        add(into, take(map::surface_cell_candidates(scope, surface.frame, &pose, surface.id, point)));
        add(into,
            take(map::surface_cell_candidates(scope, surface.frame, &pose, surface.id, midpoint(polygon[1], polygon[2]),
                                              index % 2 == 0 ? &reads : &unread)));
        const auto sample = midpoint(point, first ? polygon[1] : polygon[3]);
        record_legacy(scope, into, valid, pose, slot, sample);
        if (!first && valid.legacy())
            record_legacy(scope, into, valid, pose, slot, midpoint(polygon[1], polygon[2]));
    }
    if (placed && !world.faces.empty())
        record_span(scope, into, local, *placed, pose);
    return 4;
}

struct surface_theme {
    std::string_view name;
    theme of;
    map::effective_transform pose;
};

constexpr std::array<surface_theme, 5> themes{{
    {"identity", theme::mixed, {0, 0, 0, 0, 1}},
    {"quarter", theme::divided, {3.25, -7.125, 9.5, std::numbers::pi / 2, 2}},
    {"shallow", theme::mixed, {-9.125, 3.75, 11.5, 1.0 / 1024, 0.25}},
    {"scaled", theme::divided, {50, 250'000, -13.25, -0.77, 1.7}},
    {"legacy", theme::legacy, {-4.5, 31.375, -12.25, 0.31, 1.2}},
}};

} // namespace

TEST_SUITE("map_posed_surface") {
    TEST_CASE("seeded transformed patches, cell queries, span and legacy heights agree with managed bytes" *
              doctest::test_suite("map_posed_surface_seeds")) {
        std::ifstream fixture("fixtures/map/posed-surface-groups.tsv");
        REQUIRE(fixture.is_open());
        std::string row;
        REQUIRE(std::getline(fixture, row));
        CHECK(row == "group\tcount\titems\tkinds\tsha256");
        const fp::FpScope scope;
        words into;
        for (const auto& item : themes) {
            CAPTURE(item.name);
            group observed;
            int probes = 0;
            const map::resource_pose pose(item.pose);
            for (int i = 0; i < 48; ++i) {
                const auto generated = make_case(item.of, i);
                const auto ground = compile_case(generated.input, generated.wire());
                into.clear();
                try {
                    probes += record(scope, into, ground, pose, i);
                    observed.tally(0);
                } catch (const stopped& error) {
                    into.add(error.kind);
                    into.text(error.operation.view());
                    observed.tally(error.kind);
                }
                observed.add(into.digest());
            }
            REQUIRE(std::getline(fixture, row));
            CHECK(row == observed.row(item.name, probes));
        }
        CHECK_FALSE(std::getline(fixture, row));
    }

    TEST_CASE("half-open cell ownership follows authored corner order for either row direction") {
        const fp::FpScope scope;
        const map::resource_pose pose({-4.75, 1, 3.125, 0.6, 1.7});
        for (const auto rows : {map::row_direction::positive_z, map::row_direction::negative_z}) {
            const map::ground_frame frame{{{1, 1}, {1, 100}, rows}};
            const auto polygon = take(map::surface_cell_polygon(scope, frame, &pose, {"ground", 0, 0}, 0));
            for (std::size_t edge = 0; edge < polygon.size(); ++edge) {
                CAPTURE(static_cast<int>(rows));
                CAPTURE(edge);
                const auto point = midpoint(polygon[edge], polygon[(edge + 1) % polygon.size()]);
                CHECK(map::surface_contains(scope, polygon, point));
                CHECK(map::surface_contains(scope, polygon, point, true) == (edge == 0 || edge == 3));
            }
        }
    }

    TEST_CASE("the last slow-search cell can refuse even when none of the nine patches was read") {
        const fp::FpScope scope;
        const map::ground_frame frame{{{1, 1}, {1, 100}, map::row_direction::positive_z}};
        const map::resource_pose pose({999'997.5, 0, 0, std::numbers::pi / 4, 1});
        const auto point = take(pose.xz(scope, {ratio(1, 2), ratio(1, 2)}));
        const map::map_effective_view unread{};
        for (const map::map_effective_view* reads : {static_cast<const map::map_effective_view*>(nullptr), &unread}) {
            const auto answer = map::surface_cell_candidates(scope, frame, &pose, "ground", point, reads);
            const auto& error = std::get<map::refusal>(answer);
            CHECK(error.reason == map::refusal_reason::value_outside_range);
            CHECK(error.operation().view() == "Freeze");
            CHECK(error.actual_number() > map::pose_world_limit);
        }
    }

    TEST_CASE("a collapsed effective triangle carries the normal refusal") {
        const fp::FpScope scope;
        const map::surface_triangle line{
            {{ratio(6), ratio(2), ratio(9)}, {ratio(5), ratio(1), ratio(8)}, {ratio(4), ratio(0), ratio(7)}}};
        const auto answer = map::surface_normal(scope, line);
        const auto& error = std::get<map::refusal>(answer);
        CHECK(error.reason == map::refusal_reason::geometry_not_representable);
        CHECK(error.operation().view() == "Normal");
    }
}
