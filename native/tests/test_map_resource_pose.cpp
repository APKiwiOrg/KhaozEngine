#include "map_ground_trace.hpp"

#include "common/fp_scope.hpp"
#include "worlddata/map/resource_pose.hpp"

#include <doctest/doctest.h>

#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <cstdlib>
#include <fstream>
#include <limits>
#include <numbers>
#include <ostream>
#include <string>
#include <string_view>

namespace map = khaoz::worlddata::map;
namespace fp = khaoz::fp;
using map_ground_tests::random_source;
using map_ground_tests::words;

namespace {

constexpr auto infinity = std::numeric_limits<double>::infinity();
constexpr auto quiet_nan = std::numeric_limits<double>::quiet_NaN();

map::exact_value rational(std::int64_t n, std::int64_t d = 1) {
    map::exact_value value;
    REQUIRE(map::exact_value::make(n, d, value) == map::exact_status::ok);
    return value;
}

float component(random_source& random) { return static_cast<float>(random.below(32'769) - 16'384) / 8192.0F; }

map::exact_value exact(random_source& random) {
    const auto n = random.below(24'001) - 12'000;
    return rational(n, random.below(16'383) + 1);
}

enum class pose_group : std::uint8_t { identity, quarter, shallow, angles, tiny, limits, huge, invalid };

map::effective_transform next_pose(random_source& random, pose_group group, int index) {
    const double x = component(random) * 1024.0;
    const double y = component(random) * 8192.0;
    const double z = component(random) * 1024.0;
    const int angle = random.below(65'537) - 32'768;
    const double scale = (random.below(65'535) + 1) / 8192.0;
    switch (group) {
    case pose_group::identity:
        return {index % 2 == 0 ? 0.0 : -0.0, -0.0, -0.0, -0.0, 1};
    case pose_group::quarter:
        return {x, y, z, (angle % 9) * (std::numbers::pi / 2), scale};
    case pose_group::shallow:
        return {x, y, z, std::ldexp(angle, -28), std::ldexp(scale, -3)};
    case pose_group::angles:
        return {x, y, z, angle / 857.0, scale};
    case pose_group::tiny:
        return {x, y, z, angle / 857.0, std::ldexp(scale, -1070)};
    case pose_group::limits:
        return {std::copysign(1'000'000 - std::abs(x) / 1024, x), y, std::copysign(1'000'000 - std::abs(z) / 1024, z),
                angle / 857.0, scale};
    case pose_group::huge:
        return {x, y, z, std::ldexp(angle, 850), std::ldexp(scale, 1021)};
    case pose_group::invalid:
        switch (index % 6) {
        case 0:
            return {infinity, y, z, static_cast<double>(angle), scale};
        case 1:
            return {x, quiet_nan, z, static_cast<double>(angle), scale};
        case 2:
            return {x, y, -infinity, static_cast<double>(angle), scale};
        case 3:
            return {x, y, z, infinity, scale};
        case 4:
            return {x, y, z, static_cast<double>(angle), quiet_nan};
        default:
            return {x, y, z, static_cast<double>(angle), -scale};
        }
    }
    std::abort();
}

void add(words& into, const map::effective_transform& pose) {
    for (const double value : {pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale})
        into.add(std::bit_cast<std::uint64_t>(value));
}

void add(words& into, map::exact_point point) {
    into.add(point.x);
    into.add(point.y);
    into.add(point.z);
}

void add(words& into, map::float3 normal) { into.add(normal); }

template <typename T> void write(words& into, const map::lattice_result<T>& result) {
    if (const auto* value = std::get_if<T>(&result)) {
        into.add(0);
        add(into, *value);
    } else if (const auto* error = std::get_if<map::refusal>(&result)) {
        into.add(static_cast<std::uint16_t>(error->reason));
        into.text(error->field_path().view());
        into.text(std::string_view("\0", 1));
        into.text(error->operation().view());
        into.text(std::string_view("\0", 1));
        const auto number = [&](map::refusal_field field, double value) {
            const bool present = error->has(field);
            into.add(present);
            if (present)
                into.add(std::isnan(value) ? std::uint64_t{0x7ff8000000000000} : std::bit_cast<std::uint64_t>(value));
        };
        number(map::refusal_field::actual_number, error->actual_number());
        number(map::refusal_field::minimum_number, error->minimum_number());
        number(map::refusal_field::maximum_number, error->maximum_number());
    } else {
        CHECK(std::get<map::exact_status>(result) == map::exact_status::overflow);
        into.add(-1);
    }
}

void evaluate(const fp::FpScope& scope, words& into, pose_group group, int index) {
    random_source random(0x706f7365ULL + static_cast<std::uint64_t>(group), index);
    const auto pose = next_pose(random, group, index);
    const auto local = next_pose(random, pose_group::angles, index);
    const map::exact_point point{exact(random), exact(random), exact(random)};
    const map::float3 normal{component(random), component(random), component(random)};
    const map::resource_pose kernel(pose);
    write(into, map::valid_pose(scope, pose));
    write(into, map::compose_pose(scope, pose, local));
    write(into, kernel.point(scope, point));
    write(into, kernel.normal(scope, normal));
}

} // namespace

TEST_SUITE("map_resource_pose") {
    TEST_CASE("seeded pose operations agree bit for bit with the managed fixture" *
              doctest::test_suite("map_resource_pose_seeds")) {
        constexpr int cases = 25'000;
        constexpr std::array<std::string_view, 8> groups{"identity", "quarter-turns", "small-yaw", "angles",
                                                         "tiny",     "near-limit",    "huge",      "invalid"};
        std::ifstream file("fixtures/map/resource-pose-groups.tsv");
        REQUIRE(file.is_open());
        std::string row;
        REQUIRE(std::getline(file, row));
        CHECK(row == "group\tcount\tsha256");
        const fp::FpScope scope;
        words into;
        for (std::size_t group = 0; group < groups.size(); ++group) {
            CAPTURE(groups[group]);
            REQUIRE(std::getline(file, row));
            into.clear();
            for (int i = 0; i < cases; ++i)
                evaluate(scope, into, static_cast<pose_group>(group), i);
            CHECK(row == std::string(groups[group]) + "\t25000\t" + into.digest());
        }
        CHECK_FALSE(std::getline(file, row));
    }

    TEST_CASE("coordinate freeze accepts the inclusive axis limits and rounds ties to even") {
        const fp::FpScope scope;
        constexpr double half = 0x1p-21;
        for (double sign : {-1.0, 1.0}) {
            CHECK(std::get<map::exact_value>(map::freeze_coordinate(scope, sign * half)) == rational(0));
            CHECK(std::get<map::exact_value>(map::freeze_coordinate(scope, sign * 3 * half)) ==
                  rational(static_cast<std::int64_t>(sign) * 2, map::pose_quantum));
            CHECK(std::get<map::exact_value>(map::freeze_coordinate(scope, sign * map::pose_world_limit)) ==
                  rational(static_cast<std::int64_t>(sign * map::pose_world_limit)));
            const double beyond = std::nextafter(sign * map::pose_world_limit, sign * infinity);
            const auto over = map::freeze_coordinate(scope, beyond);
            const auto& error = std::get<map::refusal>(over);
            CHECK(error.reason == map::refusal_reason::value_outside_range);
            CHECK(error.operation().view() == "Freeze");
            CHECK(error.actual_number() == beyond);
            CHECK(error.minimum_number() == -map::pose_world_limit);
            CHECK(error.maximum_number() == map::pose_world_limit);
        }
        for (const auto value : {infinity, -infinity, quiet_nan}) {
            const auto bad = map::freeze_coordinate(scope, value);
            const auto& error = std::get<map::refusal>(bad);
            CHECK(error.reason == map::refusal_reason::value_nonfinite);
            CHECK(error.operation().view() == "Freeze");
            const bool actual_matches =
                std::isnan(value) ? std::isnan(error.actual_number()) : error.actual_number() == value;
            CHECK(actual_matches);
            CHECK_FALSE(error.has(map::refusal_field::minimum_number));
            CHECK_FALSE(error.has(map::refusal_field::maximum_number));
        }
    }

    TEST_CASE("a present identity freezes both horizontal axes and rounds height to binary32") {
        const fp::FpScope scope;
        const map::resource_pose identity({-0.0, -0.0, -0.0, -0.0, 1});
        const map::exact_point local{rational(1, 3), rational(500'000 * map::pose_quantum + 1, map::pose_quantum),
                                     rational(-1, 3)};
        const auto world = std::get<map::exact_point>(identity.point(scope, local));
        CHECK(world.x == rational(349'525, map::pose_quantum));
        CHECK(world.y == rational(500'000));
        CHECK(world.z == rational(-349'525, map::pose_quantum));
        const auto valid = std::get<map::effective_transform>(map::valid_pose(scope, identity.transform()));
        CHECK_FALSE(std::signbit(valid.x));
        CHECK_FALSE(std::signbit(valid.y));
        CHECK_FALSE(std::signbit(valid.z));
        CHECK_FALSE(std::signbit(valid.yaw_radians));
        const auto [sin, cos] = map::yaw_sin_cos(scope, -0.0);
        CHECK(std::signbit(sin));
        CHECK(cos == 1);
    }

    TEST_CASE("quarter turns freeze to the exact axes and extreme scales retain their refusal") {
        const fp::FpScope scope;
        const map::exact_point local{rational(2), rational(1), rational(3)};
        const std::array<map::exact_xz, 4> quarter_turns{{
            {rational(2), rational(3)},
            {rational(3), rational(-2)},
            {rational(-2), rational(-3)},
            {rational(-3), rational(2)},
        }};
        for (std::size_t turn = 0; turn < quarter_turns.size(); ++turn) {
            CAPTURE(turn);
            const map::resource_pose pose({0, 0, 0, static_cast<double>(turn) * (std::numbers::pi / 2), 1});
            const auto answer = std::get<map::exact_point>(pose.point(scope, local));
            const map::exact_xz horizontal{answer.x, answer.z};
            CHECK(horizontal == quarter_turns[turn]);
        }

        const map::effective_transform tiny{0, 0, 0, 0, std::numeric_limits<double>::denorm_min()};
        const map::resource_pose tiny_pose(tiny);
        CHECK(std::get<map::exact_point>(tiny_pose.point(scope, local)) == map::exact_point{});
        const auto underflow = map::compose_pose(scope, tiny, {0, 0, 0, 0, 0.5});
        const auto& range_error = std::get<map::refusal>(underflow);
        CHECK(range_error.reason == map::refusal_reason::value_outside_range);
        CHECK(range_error.field_path().view() == "$.scale");
        CHECK(range_error.actual_number() == 0);

        const map::resource_pose huge({0, 0, 0, 0, std::numeric_limits<double>::max()});
        const auto overflow = huge.xz(scope, {local.x, {}});
        const auto& nonfinite = std::get<map::refusal>(overflow);
        CHECK(nonfinite.reason == map::refusal_reason::value_nonfinite);
        CHECK(nonfinite.operation().view() == "Freeze");
        CHECK(nonfinite.actual_number() == infinity);
    }

    TEST_CASE("world limit refusal carries the owner and all three coordinates") {
        const fp::FpScope scope;
        CHECK_FALSE(map::require_within_world(scope, "room", -map::pose_world_limit, map::pose_world_limit, 0));
        const auto error = map::require_within_world(scope, "room", -42, -map::pose_world_limit - 1, 4);
        REQUIRE(error.has_value());
        if (error) {
            CHECK(error->reason == map::refusal_reason::prefab_world_coordinate_limit_exceeded);
            CHECK(error->owner_id().view() == "room");
            CHECK(error->position_x() == -42);
            CHECK(error->position_y() == -map::pose_world_limit - 1);
            CHECK(error->position_z() == 4);
            CHECK(error->limit() == static_cast<std::int64_t>(map::pose_world_limit));
            CHECK_FALSE(error->has(map::refusal_field::operation));
        }
    }
}
