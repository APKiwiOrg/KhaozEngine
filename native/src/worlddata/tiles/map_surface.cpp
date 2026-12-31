#include "map_surface.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"
#include "version_facts.hpp"
#include "water_bodies.hpp"

#include <algorithm>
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

struct grid_position {
    std::int32_t first;
    std::uint32_t offset;
};

std::int32_t centre(grid_position position, std::int32_t stride) noexcept {
    return (position.first + static_cast<std::int32_t>(position.offset)) * stride + stride / 2;
}

template <class T> std::span<const T> row_values(const std::optional<layer<T>>& values, std::size_t start) noexcept {
    return values ? std::span(*values).subspan(start) : std::span<const T>{};
}

template <class T> T value_or_zero(std::span<const T> row, std::size_t offset) noexcept {
    return row.empty() ? T{} : row[offset];
}

void read_corner_row(const fp::FpScope& scope, const product_view& view, tile_coord first, std::span<float> heights,
                     product_outcome& outcome) {
    const auto fallback = unsupplied_corner(scope, view, first.plane, outcome).height_metres;
    while (!heights.empty()) {
        const auto local_x = floor_mod(first.x, region_edge);
        const auto count = std::min(heights.size(), static_cast<std::size_t>(region_edge - local_x));
        const auto target = heights.first(count);
        const auto* body = view.resident(region_of(first.x, first.z));
        const auto* authored = body ? &body->planes[static_cast<std::size_t>(first.plane)].heights : nullptr;
        if (authored && *authored) {
            const auto index = static_cast<std::size_t>(local_index(first));
            const auto row = row_values(*authored, index).first(count);
            std::ranges::transform(row, target.begin(), [](std::int16_t cm) { return static_cast<float>(cm) * 0.01F; });
        } else if (body ? (first.plane != 0 && body->planes.front().heights.has_value())
                        : floor_mod(first.z, region_edge) == 0) {
            for (std::size_t i = 0; i < count; ++i)
                target[i] =
                    legacy_corner(scope, view, {wrap_add(first.x, static_cast<std::int32_t>(i)), first.z, first.plane},
                                  outcome)
                        .height_metres;
        } else {
            std::ranges::fill(target, fallback);
            if (!body && local_x == 0)
                target.front() = legacy_corner(scope, view, first, outcome).height_metres;
        }
        heights = heights.subspan(count);
        first.x = wrap_add(first.x, static_cast<std::int32_t>(count));
    }
}

class map_materials {
  public:
    [[nodiscard]] const catalog_material* get(const catalog_data& catalog, std::uint16_t key) {
        auto& entry = rows_[key % rows_.size()];
        if (entry.key != key)
            entry = {key, find_material(catalog, key)};
        return entry.material;
    }

  private:
    struct slot {
        std::uint32_t key = UINT32_MAX;
        const catalog_material* material = nullptr;
    };
    std::array<slot, 16> rows_{};
};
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

float map_surface::water_cell(const fp::FpScope& scope, const product_view& view, tile_coord tile, water_lookup& cached,
                              product_outcome& outcome) {
    const auto region = region_of(tile.x, tile.z);
    if (!cached.values || cached.region != region)
        cached = {region, water_at(scope, view, region, outcome)};
    return cached.values ? (*cached.values)[static_cast<std::size_t>(local_index(tile))] : missing;
}

std::vector<khaoz_tiles_map_cell> map_surface::sample_rows(const fp::FpScope& scope, const product_view& view,
                                                           khaoz_tiles_map_grid grid, product_outcome& outcome) {
    std::vector<khaoz_tiles_map_cell> result;
    result.reserve(static_cast<std::size_t>(grid.width) * grid.height);
    const bool contiguous = grid.stride == 1;
    const auto corners = contiguous ? static_cast<std::size_t>(grid.width) + 1 : 0;
    std::vector<float> lower(corners), upper(corners);
    if (contiguous)
        read_corner_row(scope, view, {grid.left, grid.bottom, plane_}, upper, outcome);
    water_lookup cached_water;
    map_materials materials;
    for (std::uint32_t row = 0; row < grid.height; ++row) {
        const auto z = centre({grid.bottom, row}, grid.stride);
        if (contiguous) {
            lower.swap(upper);
            read_corner_row(scope, view, {grid.left, wrap_add(z, 1), plane_}, upper, outcome);
        }
        std::uint32_t column = 0;
        while (column < grid.width) {
            const auto x = centre({grid.left, column}, grid.stride);
            const auto local_x = floor_mod(x, region_edge);
            const auto count = std::min(grid.width - column,
                                        static_cast<std::uint32_t>(1 + (region_edge - 1 - local_x) / grid.stride));
            const auto* body = view.resident(region_of(x, z));
            if (!body) {
                result.insert(result.end(), count, {UINT32_MAX, missing, missing});
                column += count;
                continue;
            }
            const auto& plane = body->planes[static_cast<std::size_t>(plane_)];
            const auto start = static_cast<std::size_t>(local_index({x, z, plane_}));
            const auto underlays = row_values(plane.underlay, start);
            const auto overlays = row_values(plane.overlay, start);
            const auto settings = row_values(plane.settings, start);
            for (std::uint32_t i = 0; i < count; ++i, ++column) {
                const auto offset = static_cast<std::size_t>(i) * static_cast<std::size_t>(grid.stride);
                const auto underlay = value_or_zero(underlays, offset);
                const auto* material = materials.get(*view.catalog, underlay);
                if (!material) {
                    result.push_back({UINT32_MAX, missing, missing});
                    continue;
                }
                const auto overlay = value_or_zero(overlays, offset);
                const auto chosen = overlay != 0 && materials.get(*view.catalog, overlay) ? overlay : underlay;
                const tile_coord tile{x + static_cast<std::int32_t>(offset), z, plane_};
                const auto height =
                    contiguous ? (lower[column] + lower[column + 1] + upper[column] + upper[column + 1]) * 0.25F
                               : mean_height(scope, view, tile, outcome);
                const auto water = underlay != 0 && water_material(material, value_or_zero(settings, offset))
                                       ? water_cell(scope, view, tile, cached_water, outcome)
                                       : missing;
                if (outcome.failed())
                    return {};
                result.push_back({chosen, height, water});
            }
        }
    }
    return result;
}

std::vector<khaoz_tiles_map_cell> map_surface::sample(const fp::FpScope& scope, khaoz_tiles_map_grid grid,
                                                      product_outcome& outcome) {
    std::vector<khaoz_tiles_map_cell> cells;
    if (grid.width == 0 || grid.height == 0)
        return cells;
    const auto view = product_view_of(*snapshot_, product_need::catalog);
    if (snapshot_->remembers(version_fact::checked_rows))
        return sample_rows(scope, view, grid, outcome);
    cells.reserve(static_cast<std::size_t>(grid.width) * grid.height);
    water_lookup cached_water;
    for (std::uint32_t row = 0; row < grid.height; ++row) {
        const auto z = centre({grid.bottom, row}, grid.stride);
        for (std::uint32_t column = 0; column < grid.width; ++column) {
            const auto x = centre({grid.left, column}, grid.stride);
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
            const auto water =
                is_water(view, tile, outcome) ? water_cell(scope, view, tile, cached_water, outcome) : missing;
            if (outcome.failed())
                return {};
            cells.push_back({covers ? overlay : underlay, height, water});
        }
    }
    return cells;
}

} // namespace khaoz::worlddata::tiles
