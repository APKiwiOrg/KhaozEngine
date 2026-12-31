#include "map_surface.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "water_bodies.hpp"

#include <bit>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {
constexpr float missing = std::bit_cast<float>(std::uint32_t{0xffc00000});

struct grid_axis {
    std::int32_t first;
    std::uint32_t length;
};

bool fits_axis(grid_axis axis, std::int32_t stride) noexcept {
    const auto first = static_cast<std::int64_t>(axis.first);
    const auto last = first + axis.length - 1;
    if (!std::in_range<std::int32_t>(last))
        return false;
    return std::in_range<std::int32_t>(first * stride) && std::in_range<std::int32_t>(last * stride + stride / 2);
}

float mean_height(const fp::FpScope& scope, const product_view& view, tile_coord tile, product_outcome& outcome) {
    const auto east = wrap_add(tile.x, 1);
    const auto north = wrap_add(tile.z, 1);
    const auto sw = legacy_corner(scope, view, tile, outcome).height_metres;
    const auto se = legacy_corner(scope, view, {east, tile.z, tile.plane}, outcome).height_metres;
    const auto nw = legacy_corner(scope, view, {tile.x, north, tile.plane}, outcome).height_metres;
    const auto ne = legacy_corner(scope, view, {east, north, tile.plane}, outcome).height_metres;
    return (sw + se + nw + ne) * 0.25F;
}
} // namespace

bool valid_map_grid(khaoz_tiles_map_grid grid, std::uint32_t count) noexcept {
    return grid.stride > 0 && static_cast<std::uint64_t>(grid.width) * grid.height == count &&
           count <= static_cast<std::uint32_t>(INT32_MAX) &&
           (count == 0 ||
            (fits_axis({grid.left, grid.width}, grid.stride) && fits_axis({grid.bottom, grid.height}, grid.stride)));
}

map_surface::map_surface(std::shared_ptr<const version> snapshot, std::int32_t plane)
    : snapshot_(std::move(snapshot)), plane_(plane) {}

const map_surface::region_water_cells* map_surface::water_at(const fp::FpScope& scope, const product_view& view,
                                                             region_coord region, product_outcome& outcome) {
    const std::pair key{region.rx, region.rz};
    {
        const std::scoped_lock lock(water_mutex_);
        if (const auto known = water_.find(key); known != water_.end())
            return &known->second;
    }

    const auto water = region_water(scope, view, region, plane_, outcome);
    if (outcome.failed())
        return nullptr;
    region_water_cells cells;
    cells.fill(missing);
    for (const auto& body : water.bodies) {
        for (const auto& rect : std::span(water.rectangles).subspan(body.rectangle_offset, body.rectangle_count)) {
            const tile_rect bounds{rect.x, rect.z, rect.width, rect.height};
            static_cast<void>(rect_z1(bounds, region, outcome));
            if (!outcome.failed())
                static_cast<void>(rect_x1(bounds, region, outcome));
            if (outcome.failed())
                return nullptr;
            const auto west = floor_mod(rect.x, region_edge);
            const auto south = floor_mod(rect.z, region_edge);
            for (auto z = south; z < south + rect.height; ++z)
                for (auto x = west; x < west + rect.width; ++x)
                    cells.at(static_cast<std::size_t>(z) * region_edge + static_cast<std::size_t>(x)) =
                        body.surface_y_metres;
        }
    }
    const std::scoped_lock lock(water_mutex_);
    return &water_.try_emplace(key, cells).first->second;
}

std::vector<khaoz_tiles_map_cell> map_surface::sample(const fp::FpScope& scope, khaoz_tiles_map_grid grid,
                                                      product_outcome& outcome) {
    std::vector<khaoz_tiles_map_cell> cells;
    if (grid.width == 0 || grid.height == 0)
        return cells;
    cells.reserve(static_cast<std::size_t>(grid.width) * grid.height);
    const auto view = product_view_of(*snapshot_, product_need::catalog);
    region_coord last_region{};
    const region_water_cells* last_water = nullptr;
    for (std::uint32_t row = 0; row < grid.height; ++row) {
        const auto z = (grid.bottom + static_cast<std::int32_t>(row)) * grid.stride + grid.stride / 2;
        for (std::uint32_t column = 0; column < grid.width; ++column) {
            const auto x = (grid.left + static_cast<std::int32_t>(column)) * grid.stride + grid.stride / 2;
            const tile_coord tile{x, z, plane_};
            const auto underlay = tile_value(view, tile, underlay_layer, outcome);
            const auto* material = find_material(*view.catalog, underlay);
            if (outcome.failed())
                return {};
            if (!material) {
                cells.push_back({UINT32_MAX, missing, missing});
                continue;
            }
            const auto overlay = tile_value(view, tile, overlay_layer, outcome);
            if (outcome.failed())
                return {};
            const bool covers = overlay != 0 && find_material(*view.catalog, overlay);
            const auto height = mean_height(scope, view, tile, outcome);
            if (outcome.failed())
                return {};
            float water = missing;
            if (is_water(view, tile, outcome)) {
                const auto region = region_of(x, z);
                if (!last_water || last_region != region) {
                    last_water = water_at(scope, view, region, outcome);
                    last_region = region;
                }
                if (last_water)
                    water = last_water->at(static_cast<std::size_t>(local_index(tile)));
            }
            if (outcome.failed())
                return {};
            cells.push_back({covers ? overlay : underlay, height, water});
        }
    }
    return cells;
}

} // namespace khaoz::worlddata::tiles
