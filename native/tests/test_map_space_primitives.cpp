#include "common/fp_scope.hpp"
#include "map_ground_trace.hpp"
#include "map_trace_environment.hpp"

#include "worlddata/map/membership_polygon.hpp"
#include "worlddata/map/membership_triangle.hpp"
#include "worlddata/map/space_lower_cell.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <limits>
#include <ostream>
#include <string>
#include <utility>
#include <vector>

namespace {

namespace map = khaoz::worlddata::map;
using map::exact_status;
using map::exact_value;
using map::exact_xz;
using map_ground_tests::random_source;

constexpr std::uint64_t seed = 0x7370616365ULL;
constexpr int cases = 192;

std::string ratio(exact_value value) {
    return std::to_string(value.numerator()) + "/" + std::to_string(value.denominator());
}

constexpr char bit(bool value) noexcept { return value ? '1' : '0'; }

exact_value fraction(std::int64_t n, std::int64_t d) {
    exact_value result;
    REQUIRE(exact_value::make(n, d, result) == exact_status::ok);
    return result;
}

exact_value beside(exact_value value, bool up) {
    const auto target = up ? std::numeric_limits<float>::infinity() : -std::numeric_limits<float>::infinity();
    exact_value result;
    REQUIRE(exact_value::from_single(std::nextafter(value.to_single(), target), result) == exact_status::ok);
    return result;
}

std::vector<std::string> observer(int index) {
    const khaoz::fp::FpScope scope;
    random_source random(seed, index);
    const map::membership_frame frame{static_cast<std::int16_t>(random.below(4097) - 2048),
                                      static_cast<std::int16_t>(random.below(4097) - 2048)};
    const auto scalar = [&random](int width, int exponents, int offset) {
        const auto n = random.below(width) - width / 2;
        return std::ldexp(static_cast<float>(n), random.below(exponents) - offset);
    };
    const float x = scalar(2049, 100, 64), y = scalar(1025, 16, 8), z = scalar(2049, 100, 64);
    const auto infinity = std::numeric_limits<float>::infinity();
    const std::array locals{
        x, std::nextafter(x, -infinity), std::nextafter(x, infinity), -0.0F, infinity, 0x1p-62F, 0x1p-63F, -0x1p63F};
    std::vector<std::string> rows;
    for (std::size_t i = 0; i < locals.size(); ++i) {
        map::exact_point world;
        const auto status = map::observer_world({i >= 3 ? map::membership_frame{} : frame, locals[i], y, z}, world);
        rows.push_back(status == exact_status::ok ? ratio(world.x) + "," + ratio(world.y) + "," + ratio(world.z)
                                                  : "refused");
    }
    return rows;
}

struct grid {
    int x;
    int z;
    int unit;
    int flip = 1;

    exact_xz point(int u, int v) const {
        return {fraction(x * 8LL + std::int64_t{u} * unit, 8), fraction(z * 8LL + std::int64_t{v} * unit * flip, 8)};
    }
    // NOLINTNEXTLINE(bugprone-easily-swappable-parameters)
    map::exact_point vertex(int u, int v, int y) const {
        const auto p = point(u, v);
        return {p.x, fraction(y, 3), p.z};
    }
};

std::vector<std::string> polygon(int index) {
    const khaoz::fp::FpScope scope;
    random_source random(seed, index);
    grid scene{random.below(4097) - 2048, random.below(4097) - 2048, random.below(7) + 1, index % 2 == 0 ? 1 : -1};
    if (std::abs(scene.x) <= 4)
        scene.x += 16;
    if (std::abs(scene.z) <= 4)
        scene.z += 16;
    const std::array quad{scene.point(0, 0), scene.point(4, 0), scene.point(4, 4), scene.point(0, 4)};
    std::array ring{quad[0], scene.point(2, 0), quad[1], quad[2], scene.point(2, 2), quad[3]};
    if (scene.flip < 0)
        std::ranges::reverse(ring);
    map::membership_polygon cell, rings;
    std::array<map::membership_polygon_edge, 4> cell_edges;
    std::array<map::membership_polygon_edge, 6> ring_edges;
    REQUIRE(map::membership_polygon::prepare(scope, map::membership_polygon_kind::cell, quad, cell_edges, {}, cell) ==
            exact_status::ok);
    REQUIRE(map::membership_polygon::prepare(scope, map::membership_polygon_kind::ring, ring, ring_edges, {}, rings) ==
            exact_status::ok);
    std::vector<std::string> rows;
    const auto emit = [&](exact_xz point) {
        rows.emplace_back(
            std::initializer_list<char>{bit(cell.contains(scope, point)), bit(rings.contains(scope, point))});
    };
    for (const auto p : ring) {
        emit(p);
        emit({beside(p.x, true), p.z});
        emit({beside(p.x, false), p.z});
        emit({p.x, beside(p.z, true)});
        emit({p.x, beside(p.z, false)});
    }
    constexpr std::array<std::pair<int, int>, 8> positions{
        {{0, 1}, {4, 1}, {1, 0}, {1, 4}, {1, 1}, {2, 1}, {2, 3}, {3, 2}}};
    for (const auto& [u, v] : positions)
        emit(scene.point(u, v));
    return rows;
}

std::vector<std::string> triangle(int index) {
    const khaoz::fp::FpScope scope;
    random_source random(seed, index);
    grid scene{random.below(257) - 128, random.below(257) - 128, random.below(7) + 1};
    if (std::abs(scene.x) <= 4)
        scene.x += 16;
    const auto h = random.below(201) - 100;
    const auto a = scene.vertex(0, 0, h), b = scene.vertex(4, 0, h + 4), c = scene.vertex(4, 4, h + 1),
               d = scene.vertex(0, 4, h + 3);
    std::array<map::membership_triangle, 2> faces;
    REQUIRE(map::membership_triangle::prepare(scope, index % 2 == 0 ? std::array{a, b, c} : std::array{c, b, a}, {},
                                              faces[0]) == exact_status::ok);
    REQUIRE(map::membership_triangle::prepare(scope, {a, c, d}, {}, faces[1]) == exact_status::ok);
    std::vector<std::string> rows;
    const auto emit = [&](exact_xz point) {
        std::optional<exact_value> height;
        REQUIRE(map::membership_height(scope, faces, point, height) == exact_status::ok);
        auto row = std::string{bit(faces[0].contains(scope, point, true)), ',',
                               bit(faces[1].contains(scope, point, true)), ','};
        row += std::to_string(map::membership_direction(scope, faces, point));
        row += ',';
        row += height ? ratio(*height) : "-";
        rows.push_back(std::move(row));
    };
    constexpr std::array<std::pair<int, int>, 11> positions{
        {{0, 0}, {4, 0}, {4, 4}, {0, 4}, {1, 1}, {3, 3}, {3, 1}, {1, 3}, {2, 4}, {4, 2}, {-1, 0}}};
    for (const auto& [u, v] : positions) {
        const auto point = scene.point(u, v);
        emit(point);
        emit({beside(point.x, true), point.z});
        emit({beside(point.x, false), point.z});
    }
    return rows;
}

std::vector<std::string> lower(int index) {
    random_source random(seed, index);
    const map::patch_key_view key{"ground", random.below(4097) - 2048, random.below(4097) - 2048};
    const map::patch_rectangle rectangle{random.below(61) + 1, random.below(61) + 1, 2, 2};
    const std::array<map::surface_cell, 4> cells{{{1, 0, 0, 0, 0, 0}, {}, {1, 0, 0, 0, map::cell_no_draw, 0}, {}}};
    const std::array<std::uint64_t, 1> presence{7};
    std::array<std::int32_t, 9> heights;
    for (auto& height : heights)
        height = random.below(65536) - 32768;
    const map::surface_patch_view patch{key, rectangle, heights, cells, presence, {}, {}, {}};
    const map::ground_surface surface{"ground", map::imported_metre_centimetre, 0, 1};
    const map::space_footprint footprint{{"space", key},
                                         key,
                                         {},
                                         {map::bound_kind::legacy_exterior_v1, "ground", {}},
                                         {map::bound_kind::open_top, {}, {}}};
    auto physical = footprint;
    physical.lower.kind = map::bound_kind::support_floor;
    const auto cell = [&](int slot, const map::space_footprint& shape) {
        const auto result = map::classify_lower_patch("footprint", shape, surface, patch, slot);
        const auto& failure = result.failure;
        auto row = std::to_string(static_cast<int>(result.kind)) + "," + std::to_string(result.patch.slot_x) + "," +
                   std::to_string(result.patch.slot_z) + "," + std::to_string(result.slot) + ",";
        row.append(result.tag ? result.tag->policy : "-").append(",");
        if (!failure)
            return row + "-1,-,0,-,-,-";
        const auto& detail = failure->detail;
        row.append(std::to_string(static_cast<int>(detail.reason))).append(",").append(detail.field_path().view());
        row.append(",").append(std::to_string(detail.actual_integer())).append(",").append(detail.record_id().view());
        row.append(",").append(detail.surface_id().view()).append(",").append(failure->space_id.value_or("-"));
        return row;
    };
    const int slot = rectangle.min_z * 64 + rectangle.min_x;
    std::vector rows{cell(slot, footprint),      cell(slot + 1, footprint), cell(slot + 64, footprint),
                     cell(slot + 65, footprint), cell(slot - 1, footprint), cell(slot + 1, physical)};
    constexpr std::array corners{1, 2, 4, 5};
    for (const auto corner : corners)
        heights[static_cast<std::size_t>(corner)] = 32768 + random.below(1000);
    for (const auto corner : corners) {
        rows.push_back(cell(slot + 1, footprint));
        heights[static_cast<std::size_t>(corner)] = 0;
    }
    return rows;
}

void compare_fixture(std::string_view name, const std::vector<std::string>& rows) {
    std::ifstream file("fixtures/map/" + std::string(name), std::ios::binary);
    REQUIRE(file.is_open());
    std::string expected;
    for (const auto& row : rows) {
        REQUIRE(std::getline(file, expected));
        if (expected.ends_with('\r'))
            expected.pop_back();
        CHECK(row == expected);
    }
    CHECK(!std::getline(file, expected));
}

} // namespace

TEST_SUITE("map_spaces") {

    TEST_CASE("seeded coordinates and ownership and lower classification match C#") {
        constexpr std::array names{"observer", "polygon", "triangle", "lower"};
        constexpr std::array traces{observer, polygon, triangle, lower};
        std::vector<std::string> groups{"group\tcount\titems\tkinds\tsha256"};
        std::vector<std::string> readable{"group\tcase\tplace\tanswer"};
        const auto dump = map_trace::environment("KE_MAP_SPACES_DUMP");
        for (std::size_t kind = 0; kind < names.size(); ++kind) {
            map_ground_tests::group group;
            map_ground_tests::words words;
            std::ofstream details;
            if (dump)
                details.open(std::filesystem::path(*dump) / (std::string(names[kind]) + ".native.tsv"));
            for (int i = 0; i < cases; ++i) {
                const auto answers = traces[kind](i);
                for (std::size_t place = 0; place < answers.size(); ++place) {
                    auto row = std::string(names[kind]) + "\t" + std::to_string(i) + "\t" + std::to_string(place) +
                               "\t" + answers[place];
                    words.clear();
                    words.text(row);
                    group.add(words.digest());
                    if (details.is_open())
                        details << row << '\n';
                    if (i < 4)
                        readable.push_back(std::move(row));
                }
            }
            groups.push_back(group.row(names[kind], cases));
        }
        compare_fixture("space-primitive-groups.tsv", groups);
        compare_fixture("space-primitive-cases.tsv", readable);
    }

} // TEST_SUITE
