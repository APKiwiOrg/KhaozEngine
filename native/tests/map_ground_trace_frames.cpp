#include "map_ground_trace.hpp"

#include "common/fp_scope.hpp"
#include "worlddata/map/ground_legacy.hpp"

#include <doctest/doctest.h>

#include <cmath>
#include <ostream>

namespace map_ground_tests {
namespace {

using map::exact_status;
using map::exact_value;
using map::exact_xz;

constexpr std::uint64_t seed = 0x6672616d65ULL;

exact_value made(std::int64_t numerator, std::int64_t denominator) noexcept {
    exact_value value;
    map::exact_value::make(numerator, denominator, value);
    return value;
}

exact_value value_of(random_source& random) noexcept {
    switch (random.below(5)) {
    case 0: {
        const auto n = random.below(2001) - 1000;
        return made(n, random.below(64) + 1);
    }
    case 1: {
        const auto n = std::bit_cast<std::int64_t>(random.next());
        return made(n, static_cast<std::int64_t>((random.next() >> 1U) | 1U));
    }
    case 2:
        return made(std::bit_cast<std::int64_t>(random.next()), 1);
    case 3:
        return made(random.below(2001) - 1000, 1);
    default: {
        const auto n = random.below(3) == 0 ? INT64_MIN : INT64_MAX;
        return made(n, random.below(2) + 1);
    }
    }
}

float single(random_source& random) noexcept {
    const auto bits = static_cast<std::uint32_t>(random.next());
    if (random.below(3) == 0)
        return std::bit_cast<float>(bits);
    return static_cast<float>(random.below(200001) - 100000) / 64.0F;
}

/// NaN payloads are not part of the contract.
void canonical(words& into, float value) {
    into.add(static_cast<std::int64_t>(std::isnan(value) ? 0x7fc00000U : std::bit_cast<std::uint32_t>(value)));
}

/// Writes a value, a refusal or the overflow that carries none.
template <typename T, typename Write> void result(words& into, const map::lattice_result<T>& of, Write write) {
    if (const auto* value = std::get_if<T>(&of))
        write(*value);
    else if (const auto* error = std::get_if<map::refusal>(&of))
        into.text(refused(*error));
    else
        into.text("overflow");
}

void frame_case(random_source& random, words& into) {
    constexpr std::array<std::pair<int, int>, 8> units{
        {{1, 1}, {1, 100}, {2, 1}, {13, 17}, {INT32_MAX, 1}, {1, INT32_MAX}, {64, 1}, {0, 0}}};
    const auto unit = [&] {
        const auto count = random.chance(10) ? units.size() : units.size() - 1;
        const auto [top, bottom] = units[static_cast<std::size_t>(random.below(static_cast<int>(count)))];
        return map::lattice_unit{top, bottom};
    };
    const auto cell_unit = unit();
    const auto height_unit = unit();
    const int rows = random.chance(10) ? 2 : random.below(2);
    const int datum = random.chance(12) ? 1 : 0;
    const map::ground_frame frame{{cell_unit, height_unit, static_cast<map::row_direction>(rows)},
                                  static_cast<std::uint8_t>(datum)};
    const auto first_x = value_of(random);
    const exact_xz first{first_x, value_of(random)};
    const auto second_x = value_of(random);
    exact_xz second{second_x, value_of(random)};
    const auto slot = [&] {
        return random.chance(5) ? std::bit_cast<std::int64_t>(random.next()) : std::int64_t{random.below(7) - 3};
    };
    const auto slot_x = slot();
    const auto slot_z = slot();
    const int cell = random.below(4100) - 2;
    const std::string_view id = random.chance(16) ? "  " : "ground";
    if (random.chance(16))
        second.x = first.x;
    if (random.chance(16))
        second.z = first.z;
    result(into, map::address_of(frame, first), [&](const map::lattice_address& at) {
        into.add(at.x);
        into.add(at.z);
        into.add(at.denominator);
    });
    result(into, map::cell_rect(frame, {id, slot_x, slot_z}, cell), [&](const std::array<exact_xz, 2>& rect) {
        for (const auto& corner : rect) {
            into.add(corner.x);
            into.add(corner.z);
        }
    });
    result(into, map::cell_range(frame, first, second), [&](const map::lattice_rect& range) {
        into.add(range.min_x);
        into.add(range.min_z);
        into.add(range.max_x);
        into.add(range.max_z);
    });
    if (map::check_frame(frame).has_value())
        return;
    map::lattice_cell under{};
    if (map::cell_under(frame, first, under) == exact_status::ok) {
        into.add(under.x);
        into.add(under.z);
    } else {
        into.text("overflow");
    }
    const khaoz::fp::FpScope scope;
    const map::support_grid grid(frame);
    const float world_x = single(random);
    const float world_z = single(random);
    const map::float_xz world{world_x, world_z};
    const auto at = grid.locate(scope, world);
    into.add(at.x);
    into.add(at.z);
    canonical(into, at.local_x);
    canonical(into, at.local_z);
    const auto column = std::bit_cast<std::int64_t>(random.next());
    const auto row = std::int64_t{random.below(9) - 4};
    const auto inside = grid.local_in(scope, world, {column, row});
    canonical(into, inside.x);
    canonical(into, inside.z);
}

std::int32_t legacy_corner(random_source& random) noexcept {
    if (random.below(4) == 0)
        return std::bit_cast<std::int32_t>(static_cast<std::uint32_t>(random.next()));
    return random.below(65536) - 32768;
}

/// Heights at the ends of the 16 bit range, and a surface that is not quite the old tile one.
void legacy_recipe(random_source& random, ground_case& of) {
    if (random.chance(4)) {
        for (auto& height : of.heights) {
            switch (random.below(16)) {
            case 0:
                height = INT16_MIN;
                break;
            case 1:
                height = INT16_MAX;
                break;
            case 2:
                height = INT16_MIN - 1;
                break;
            case 3:
                height = INT16_MAX + 1;
                break;
            default:
                height = random.below(65536) - 32768;
                break;
            }
        }
    }
    if (!random.chance(8))
        return;
    switch (random.below(5)) {
    case 0:
        of.input.policy = 0;
        break;
    case 1:
        of.input.rows = 0;
        break;
    case 2:
        of.input.cell_top = 2;
        break;
    case 3:
        of.input.height_bottom = 1;
        break;
    default:
        of.input.datum = 1;
        break;
    }
}

} // namespace

std::string frames_row(int count, words& into) {
    group result_group;
    for (int i = 0; i < count; ++i) {
        random_source random(seed, i);
        into.clear();
        frame_case(random, into);
        result_group.add(into.digest());
    }
    return result_group.row("frames", count);
}

std::string legacy_row(int count, words& into) {
    group result_group;
    for (int i = 0; i < count; ++i) {
        random_source random(seed + 1, i);
        into.clear();
        const map::cell_corners corners{legacy_corner(random), legacy_corner(random), legacy_corner(random),
                                        legacy_corner(random)};
        const float fx = single(random);
        const float fz = single(random);
        {
            const khaoz::fp::FpScope scope;
            canonical(into, map::legacy_bilinear(scope, corners, fx, fz));
        }
        auto made_case = make_case(theme::legacy, i % 2000);
        legacy_recipe(random, made_case);
        auto input = made_case.input;
        auto decoded = map::decode_surface_patch(made_case.wire(), {"ground", input.slot_x, input.slot_z});
        const auto* patch = std::get_if<map::surface_patch>(&decoded);
        REQUIRE(patch != nullptr);
        const auto x = input.slot_x * 64 + made_case.min_x + random.below(made_case.width + 2) - 1;
        const auto z = input.slot_z * 64 + made_case.min_z + random.below(made_case.depth + 2) - 1;
        const auto world_x = made(x * 256 + random.below(257), 256);
        auto world_z = made(z * 256 + random.below(257), 256);
        world_z.negate(world_z);
        if (random.chance(20))
            input.id = "other";
        const auto answer = map::legacy_height_metres(input.surface(), *patch, {world_x, world_z});
        if (answer.status == map::legacy_status::ok)
            canonical(into, answer.metres);
        else
            into.text(answer.status == map::legacy_status::overflow ? "overflow" : "argument");
        result_group.add(into.digest());
    }
    return result_group.row("legacy", count);
}

std::string tables_row(int count, words& into) {
    group result_group;
    for (int i = 0; i < count; ++i) {
        random_source random(seed + 2, i);
        into.clear();
        const auto cut = static_cast<std::uint8_t>(i % 5);
        const auto rotation = static_cast<std::uint8_t>(i / 5 % 5);
        const auto topology = static_cast<std::uint8_t>(i / 25 % 4);
        const auto corner = [&] {
            if (random.below(4) == 0)
                return std::bit_cast<std::int32_t>(static_cast<std::uint32_t>(random.next()));
            return std::int32_t{random.below(3)};
        };
        const map::cell_corners heights{corner(), corner(), corner(), corner()};
        const auto split = map::split_sw_ne(heights, {cut, rotation, topology});
        const auto* error = std::get_if<map::refusal>(&split);
        const bool diagonal = error == nullptr && std::get<bool>(split);
        if (error == nullptr)
            into.add(diagonal ? 1 : 0);
        else
            into.text(refused(*error));
        map::cell_triangles triangles{};
        const auto made_count = map::triangulate(cut, rotation, diagonal, triangles);
        into.add(static_cast<std::int64_t>(made_count));
        std::array<std::uint8_t, 4> segments{};
        for (auto& edge : segments)
            edge = static_cast<std::uint8_t>(random.below(2) == 0 ? 0 : random.below(65));
        for (std::size_t t = 0; t < made_count; ++t) {
            into.add(static_cast<std::int64_t>(triangles[t].a));
            into.add(static_cast<std::int64_t>(triangles[t].b));
            into.add(static_cast<std::int64_t>(triangles[t].c));
            into.add(triangles[t].overlay ? 1 : 0);
            into.add(static_cast<std::int64_t>(map::count_children(triangles[t], segments)));
        }
        result_group.add(into.digest(), error == nullptr ? std::nullopt : std::optional(error->reason));
    }
    return result_group.row("tables", count);
}

} // namespace map_ground_tests
