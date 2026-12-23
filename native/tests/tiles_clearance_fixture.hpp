#pragma once

#include "tiles_manifest_frame.hpp"
#include "tiles_trace_rows.hpp"
#include "worlddata/tiles/clearance_geometry.hpp"

#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <stdexcept>
#include <string_view>
#include <utility>
#include <vector>

#include <doctest/doctest.h>

namespace khaoz::test {

/// Storage for one input, which the kernel only borrows.
struct mesh_input {
    std::vector<worlddata::tiles::vec3> positions;
    std::vector<std::int32_t> indices;
    [[nodiscard]] worlddata::tiles::mesh_view view() const { return {positions, indices}; }
};

/// Ends the test when the kernel refused what it should accept.
template <typename Value> Value taken(std::optional<Value> held) {
    if (!held)
        throw std::runtime_error("The kernel refused this input");
    return std::move(*held);
}

inline worlddata::tiles::clearance_mesh accept(const fp::FpScope& scope, const mesh_input& input) {
    auto result = worlddata::tiles::validate_mesh(scope, input.view());
    REQUIRE(result.fault == worlddata::tiles::mesh_fault::none);
    return taken(std::move(result.mesh));
}

using point_bits = std::array<std::uint32_t, 3>;

inline point_bits bits(const worlddata::tiles::vec3& point) {
    return {std::bit_cast<std::uint32_t>(point.x), std::bit_cast<std::uint32_t>(point.y),
            std::bit_cast<std::uint32_t>(point.z)};
}

inline std::vector<point_bits> bits(std::span<const worlddata::tiles::vec3> points) {
    std::vector<point_bits> values;
    values.reserve(points.size());
    for (const auto& point : points)
        values.push_back(bits(point));
    return values;
}

} // namespace khaoz::test

namespace khaoz::worlddata::tiles::trace {

inline vec3 read_vector(row_reader& input) {
    const auto x = single(input), y = single(input);
    return {x, y, single(input)};
}

inline test::mesh_input read_mesh(row_reader& input) {
    test::mesh_input mesh;
    for (auto count = input.word(); count != 0; --count)
        mesh.positions.push_back(read_vector(input));
    for (auto count = input.word(); count != 0; --count)
        mesh.indices.push_back(integer(input));
    return mesh;
}

inline void add_vector(manifest_frame& rows, std::uint32_t first, const vec3& value) {
    rows.number(first, field_type::f32, std::optional(value.x));
    rows.number(first + 1, field_type::f32, std::optional(value.y));
    rows.number(first + 2, field_type::f32, std::optional(value.z));
}

inline void add_count(manifest_frame& rows, std::uint32_t id, std::size_t count) {
    rows.number(id, field_type::u32, std::optional(static_cast<std::uint32_t>(count)));
}

/// Fields 1 to 6 of a sample outcome.
inline void add_samples(manifest_frame& rows, const samples_result& result) {
    const auto& [samples, fault] = result;
    REQUIRE(fault != sample_fault::too_many_points);
    REQUIRE(samples.has_value() == (fault == sample_fault::none));
    rows.present_row(1, samples.has_value());
    rows.text(2, samples ? std::nullopt : std::optional<std::string_view>("pitch"));
    if (!samples)
        return;
    add_count(rows, 3, samples->points.size());
    for (const auto& point : samples->points)
        add_vector(rows, 4, point);
}

} // namespace khaoz::worlddata::tiles::trace
