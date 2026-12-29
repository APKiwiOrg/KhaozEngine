#include "water_cell_plan.hpp"

#include "paint_clip.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <charconv>
#include <cmath>
#include <limits>
#include <string_view>

namespace khaoz::worlddata::map {
namespace {

constexpr std::int64_t max_cells = 262'144;

struct grid_rect {
    std::int64_t min_x;
    std::int64_t min_z;
    std::int64_t max_x;
    std::int64_t max_z;
};

std::string hex_float(float value) {
    std::array<char, 8> digits;
    const auto bits = std::bit_cast<std::uint32_t>(value);
    const auto converted = std::to_chars(digits.data(), digits.data() + digits.size(), bits, 16);
    const auto count = static_cast<std::size_t>(converted.ptr - digits.data());
    return std::string(digits.size() - count, '0').append(digits.data(), count);
}

template <typename Integer> Integer grid_number(double value) {
    constexpr int exponent = std::numeric_limits<Integer>::digits;
    const double limit = std::ldexp(1., exponent);
    if (!std::isfinite(value) || value < -limit || value >= limit)
        throw paint::precision_error{};
    return static_cast<Integer>(value);
}

std::int64_t count(grid_rect range) {
    constexpr auto maximum = static_cast<std::uint64_t>(std::numeric_limits<std::int64_t>::max());
    const auto width = static_cast<std::uint64_t>(range.max_x) - static_cast<std::uint64_t>(range.min_x);
    const auto height = static_cast<std::uint64_t>(range.max_z) - static_cast<std::uint64_t>(range.min_z);
    const auto total = product(width, height);
    if (width > maximum || height > maximum || total > uint128::from(maximum))
        throw paint::precision_error{};
    return static_cast<std::int64_t>(total.low);
}

struct cell_interval {
    double minimum;
    double maximum;
};

struct cell_axis {
    std::int64_t index;
    float size;
};

cell_interval coordinate(cell_axis axis) {
    const auto [index, size] = axis;
    const auto scale = static_cast<double>(size);
    return {static_cast<double>(index) * scale, static_cast<double>(index + 1) * scale};
}

grid_rect owners(cell_interval x, cell_interval z, float size) {
    return {grid_number<std::int32_t>(std::floor(x.minimum / size)),
            grid_number<std::int32_t>(std::floor(z.minimum / size)),
            grid_number<std::int32_t>(std::ceil(x.maximum / size)),
            grid_number<std::int32_t>(std::ceil(z.maximum / size))};
}

} // namespace

std::string water_cell_geometry_policy(water_cell_grid grid) {
    return "kemap/water-cell/1/grid-origin-0-0/half-open/x-slab-fan/" + hex_float(grid.cell_size) + "/tiles/" +
           hex_float(grid.tile_size);
}

water_geometry::bounds water_cell_extent(water_exact_storage& storage, water_cell_grid grid,
                                         water_cell_address address) {
    const fp::FpScope scope;
    const auto x = coordinate({address.x, grid.cell_size});
    const auto z = coordinate({address.z, grid.cell_size});
    const auto tile_x = coordinate({address.owner_x, grid.tile_size});
    const auto tile_z = coordinate({address.owner_z, grid.tile_size});
    return {{storage.from_double(std::max(x.minimum, tile_x.minimum)),
             storage.from_double(std::max(z.minimum, tile_z.minimum))},
            {storage.from_double(std::min(x.maximum, tile_x.maximum)),
             storage.from_double(std::min(z.maximum, tile_z.maximum))}};
}

water_cell_selection select_water_cells(std::span<const water_convex_part* const> parts,
                                        const water_geometry::bounds& window, water_cell_grid grid,
                                        water_pair_budget& pairs, std::int64_t& candidates,
                                        scene_acquisition_admission::workspace* scene) {
    const fp::FpScope scope;
    water_cell_selection selected;
    auto& memory = *std::pmr::new_delete_resource();
    std::optional<scene_acquisition_admission::workspace> preparation;
    if (scene)
        preparation.emplace(scene->subscope());
    for (const auto* part : parts) {
        if (preparation)
            preparation->reserve(64U + 32U * (part->ring.size() + 4U));
        water_exact_storage part_storage(memory);
        const auto clipped = water_geometry::clip_to_rect(part_storage, part->ring, window);
        if (clipped.empty())
            continue;
        paint::arithmetic math(memory);
        const auto box = paint::polygon_bounds(math, clipped);
        const auto size = static_cast<double>(grid.cell_size);
        const grid_rect range{grid_number<std::int64_t>(std::floor(box.minimum.x.to_double(scope) / size)),
                              grid_number<std::int64_t>(std::floor(box.minimum.z.to_double(scope) / size)),
                              grid_number<std::int64_t>(std::ceil(box.maximum.x.to_double(scope) / size)),
                              grid_number<std::int64_t>(std::ceil(box.maximum.z.to_double(scope) / size))};
        const auto prospective = count(range);
        if (prospective > std::numeric_limits<std::int64_t>::max() - candidates)
            throw paint::precision_error{};
        candidates += prospective;
        if (candidates > max_cells)
            throw water_cell_capacity{water_cell_limit::candidates};
        if (preparation)
            preparation->reserve(64U * static_cast<std::uint64_t>(prospective));
        pairs.charge(static_cast<std::uint64_t>(prospective));
        for (auto z = range.min_z; z < range.max_z; ++z) {
            for (auto x = range.min_x; x < range.max_x; ++x) {
                const auto tiles =
                    owners(coordinate({x, grid.cell_size}), coordinate({z, grid.cell_size}), grid.tile_size);
                const auto storage_owners = count(tiles);
                if (storage_owners > max_cells - static_cast<std::int64_t>(selected.keys.size()))
                    throw water_cell_capacity{water_cell_limit::storage_owners};
                pairs.charge(static_cast<std::uint64_t>(storage_owners));
                if (preparation)
                    preparation->reserve(80U * static_cast<std::uint64_t>(storage_owners));
                for (auto owner_z = tiles.min_z; owner_z < tiles.max_z; ++owner_z) {
                    for (auto owner_x = tiles.min_x; owner_x < tiles.max_x; ++owner_x) {
                        water_exact_storage tile_storage(memory);
                        const water_cell_address address{static_cast<std::int32_t>(owner_x),
                                                         static_cast<std::int32_t>(owner_z), x, z};
                        const auto extent = water_cell_extent(tile_storage, grid, address);
                        if (!water_geometry::clip_to_rect(tile_storage, clipped, extent).empty() &&
                            selected.keys.insert(address).second)
                            selected.first_seen.push_back(address);
                    }
                }
            }
        }
    }
    if (preparation) {
        const auto bytes = 80U * selected.keys.size();
        preparation->keep(bytes);
        preparation->transfer_to(*scene, bytes);
    }
    return selected;
}

} // namespace khaoz::worlddata::map
