#include "placement_cells.hpp"

#include "common/fp_scope.hpp"

#include <cmath>
#include <limits>
#include <optional>

namespace khaoz::worlddata::map {
namespace {

struct placement_grid {
    double region;
    double divisions;

    [[nodiscard]] double boundary(std::int64_t cell) const noexcept {
        return region * static_cast<double>(cell) / divisions;
    }

    [[nodiscard]] std::optional<std::int32_t> cell(double position) const noexcept {
        constexpr auto low = std::numeric_limits<std::int32_t>::min();
        constexpr auto high = std::numeric_limits<std::int32_t>::max();
        const double first = std::floor(position / (region / divisions));
        if (!std::isfinite(first) || first < low || first > high)
            return std::nullopt;
        auto index = static_cast<std::int64_t>(first);
        if (position < boundary(index))
            --index;
        else if (position >= boundary(index + 1))
            ++index;
        if (index < low || index > high)
            return std::nullopt;
        return static_cast<std::int32_t>(index);
    }
};

std::variant<placement_grid, refusal> placement_cell_grid(float tile_size) noexcept {
    constexpr double region_tiles = 64;
    constexpr double max_cell_edge = 1024;
    if (!std::isfinite(tile_size) || tile_size <= 0.0F)
        return refusal(refusal_reason::value_outside_range)
            .field_path("TileSize")
            .actual_number(tile_size)
            .minimum_number(0.0);
    const auto edge = region_tiles * static_cast<double>(tile_size);
    return placement_grid{edge, std::ceil(edge / max_cell_edge)};
}

scene_box coverage(const placement_cell_key& key, const placement_grid& grid) noexcept {
    return {grid.boundary(key.x),
            0,
            grid.boundary(key.z),
            grid.boundary(static_cast<std::int64_t>(key.x) + 1),
            0,
            grid.boundary(static_cast<std::int64_t>(key.z) + 1)};
}

} // namespace

std::optional<std::int64_t> placement_anchor_metres(double position) noexcept {
    const auto value = std::floor(position);
    if (!std::isfinite(value) || value < -0x1p63 || value >= 0x1p63)
        return std::nullopt;
    return static_cast<std::int64_t>(value);
}

std::variant<placement_cell_key, refusal> placement_cell_for(std::string_view layer, placement_xz position,
                                                             float tile_size, bool roof) noexcept {
    const fp::FpScope fp;
    const auto grid = placement_cell_grid(tile_size);
    if (const auto* error = std::get_if<refusal>(&grid))
        return *error;
    const auto& grid_value = *std::get_if<placement_grid>(&grid);
    const auto x = grid_value.cell(position.x), z = grid_value.cell(position.z);
    if (!x || !z)
        return refusal(refusal_reason::geometry_not_representable);
    return placement_cell_key{layer, *x, *z, 0, roof ? 1 : 0};
}

std::variant<placement_domain, refusal> placement_cell_domain(float tile_size, const placement_cell_key& key,
                                                              std::int64_t anchor_y) noexcept {
    const fp::FpScope fp;
    if (key.plane != 0 || (key.cohort != 0 && key.cohort != 1))
        return refusal(refusal_reason::value_outside_range)
            .field_path(key.plane != 0 ? "Plane" : "Cohort")
            .actual_integer(key.plane != 0 ? key.plane : key.cohort)
            .layer_id(key.layer);
    const auto grid = placement_cell_grid(tile_size);
    if (const auto* error = std::get_if<refusal>(&grid))
        return *error;
    const auto box = coverage(key, *std::get_if<placement_grid>(&grid));
    const auto x = placement_anchor_metres(box.min_x), z = placement_anchor_metres(box.min_z);
    if (!x || !z)
        return refusal(refusal_reason::geometry_not_representable);
    const auto dx = static_cast<double>(*x), dz = static_cast<double>(*z);
    return placement_domain{{*x, anchor_y, *z},
                            {static_cast<float>(box.min_x - dx), static_cast<float>(box.min_z - dz)},
                            {static_cast<float>(box.max_x - dx), static_cast<float>(box.max_z - dz)}};
}

std::variant<scene_box, refusal> placement_cell_coverage(const placement_cell_key& key, float tile_size) noexcept {
    const fp::FpScope fp;
    const auto grid = placement_cell_grid(tile_size);
    if (const auto* error = std::get_if<refusal>(&grid))
        return *error;
    return coverage(key, *std::get_if<placement_grid>(&grid));
}

} // namespace khaoz::worlddata::map
