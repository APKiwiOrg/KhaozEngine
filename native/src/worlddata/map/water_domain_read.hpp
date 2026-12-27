#pragma once

#include "surface_records.hpp"
#include "water_input.hpp"

#include <numeric>

namespace khaoz::worlddata::map::water_wire {

inline constexpr std::array<std::string_view, 2> row_names{"PositiveZ", "NegativeZ"};
inline constexpr std::array<std::string_view, 1> datum_names{"WorldY0"};

[[nodiscard]] lattice_address make_address(std::int64_t x, std::int64_t z, std::int32_t denominator);

template <typename Value> lattice_unit read_unit(const Value& value, std::string_view path) {
    const fields parts(value, std::array<std::string_view, 2>{"numerator", "denominator"}, path);
    const auto numerator = integer(parts[0]);
    const auto denominator = integer(parts[1]);
    if (numerator <= 0 || denominator <= 0)
        reject(refusal(refusal_reason::value_outside_range)
                   .field_path(numerator <= 0 ? "numerator" : "denominator")
                   .actual_integer(numerator <= 0 ? numerator : denominator)
                   .minimum_integer(1));
    if (std::gcd(numerator, denominator) != 1)
        reject(refusal(refusal_reason::surface_unit_unreduced).numerator(numerator).denominator(denominator));
    return {numerator, denominator};
}

template <typename Value> lattice_frame read_frame(const Value& value, std::string_view path) {
    constexpr std::array<std::string_view, 4> names{"cellUnitMetres", "heightUnitMetres", "rowDirection", "datum"};
    const fields members(value, names, path);
    const auto cell = read_unit(members[0], member_path(path, names[0]));
    const auto height = read_unit(members[1], member_path(path, names[1]));
    const auto direction = named(members[2], member_path(path, names[2]), row_names, "MapRowDirection");
    (void)named(members[3], member_path(path, names[3]), datum_names, "MapHeightDatum");
    return {cell, height, static_cast<row_direction>(direction)};
}

template <typename Value> lattice_address read_address(const Value& value, std::string_view path) {
    const fields members(value, std::array<std::string_view, 3>{"x", "z", "d"}, path);
    const auto x = decimal(members[0], member_path(path, "x"));
    const auto z = decimal(members[1], member_path(path, "z"));
    return make_address(x, z, integer(members[2]));
}

template <typename Storage, typename Value>
water_domain read_domain(Storage& storage, const Value& value, std::string_view path) {
    const fields members(value, std::array<std::string_view, 3>{"frame", "rects", "rings"}, path);
    const auto rects =
        rows(storage, members[1], member_path(path, "rects"), [](const Value& item, std::string_view at) {
            constexpr std::array<std::string_view, 4> names{"minX", "minZ", "maxX", "maxZ"};
            const fields rect(item, names, at);
            const auto read = [&](std::size_t i) { return decimal(rect[i], member_path(at, names[i])); };
            return water_rect{read(0), read(1), read(2), read(3)};
        });
    const auto rings =
        rows(storage, members[2], member_path(path, "rings"), [&](const Value& item, std::string_view at) {
            const fields ring(item, std::array<std::string_view, 1>{"vertices"}, at);
            return rows(storage, ring[0], member_path(at, "vertices"), read_address<Value>);
        });
    return {read_frame(members[0], member_path(path, "frame")), rects, rings};
}

} // namespace khaoz::worlddata::map::water_wire
