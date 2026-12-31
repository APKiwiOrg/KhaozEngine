#include "ground_snapshot.hpp"

#include "common/fp_scope.hpp"
#include "corner_rectangle.hpp"
#include "digest_rows.hpp"
#include "ground_lattice.hpp"
#include "ground_triangles.hpp"

#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstddef>
#include <limits>
#include <span>
#include <stdexcept>
#include <string_view>
#include <tuple>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::size_t side = region_edge;
constexpr std::size_t stride = side + 1;
using corner_grid = std::array<std::int16_t, stride * stride>;

std::vector<region_coord> ordered_regions(const product_view& view) {
    std::vector<region_coord> regions;
    regions.reserve(view.order.size());
    for (const auto region : view.order)
        regions.push_back(region);
    std::ranges::sort(regions, {}, [](region_coord region) { return std::pair(region.rz, region.rx); });
    return regions;
}

// The v1 identity formats the managed enums by their names, or by number for an unknown value.
void append_shape(digest_rows& digest, std::uint8_t shape) {
    constexpr std::array<std::string_view, 4> names{"Full", "DiagonalHalf", "CornerQuarter", "CornerThreeQuarter"};
    if (shape < names.size())
        digest.append(names[shape]);
    else
        digest.append(shape);
}

void append_settings(digest_rows& digest, std::uint8_t settings) {
    constexpr std::array<std::string_view, 5> names{"Blocked", "Indoors", "Bridge", "NoDraw", "FeatherOverlay"};
    if (settings == 0) {
        digest.append("None");
    } else if (settings >= (1U << names.size())) {
        digest.append(settings);
    } else {
        bool first = true;
        for (std::size_t bit = 0; bit < names.size(); ++bit)
            if ((settings & (1U << bit)) != 0) {
                if (!first)
                    digest.append(", ");
                digest.append(names[bit]);
                first = false;
            }
    }
}

template <layer_element T> T cell_value(const std::optional<layer<T>>& row, std::size_t index) {
    return row ? row->at(index) : T{};
}

void append_content_tiles(digest_rows& digest, const corner_grid& heights, const region_plane& rows) {
    for (std::size_t z = 0; z < side; ++z)
        for (std::size_t x = 0; x < side; ++x) {
            const auto index = z * side + x;
            digest.append(heights[z * stride + x]);
            digest.append('/');
            digest.append(cell_value(rows.underlay, index));
            digest.append('/');
            digest.append(cell_value(rows.overlay, index));
            digest.append('/');
            append_shape(digest, cell_value(rows.overlay_shape, index));
            digest.append('/');
            digest.append(cell_value(rows.overlay_rotation, index));
            digest.append('/');
            append_settings(digest, cell_value(rows.settings, index));
            digest.append('\n');
        }
}

void append_content_objects(digest_rows& digest, const region_block& body) {
    std::vector<object_ref> objects;
    objects.reserve(object_count(body));
    for (std::size_t index = 0; index < object_count(body); ++index)
        objects.push_back(borrowed(object_in(body, index)));
    std::ranges::stable_sort(objects, {}, &object_ref::id);
    for (const auto& object : objects) {
        digest.append(object.id);
        digest.append('/');
        digest.utf16_text(object.archetype_id);
        digest.row('/', object.plane, '/', object.x, '/', object.z, '/', object.rotation);
    }
}

void append_movement_cell(ground_snapshot& snapshot, tile_coord tile, cell_cut authored, std::uint16_t overlay,
                          corner_heights_cm heights, float size) {
    std::array<lattice_triangle, 4> layout{};
    const auto split = split_sw_ne(heights, authored);
    const auto count =
        triangulate({overlay == 0 ? tile_cut::Full : authored.shape, authored.raw_rotation}, split, layout);
    const std::array<vec3, 4> corners{{{0.0F, static_cast<float>(heights.sw) * 0.01F, -0.0F},
                                       {size, static_cast<float>(heights.se) * 0.01F, -0.0F},
                                       {0.0F, static_cast<float>(heights.nw) * 0.01F, -size},
                                       {size, static_cast<float>(heights.ne) * 0.01F, -size}}};
    snapshot.cells.push_back({tile.x, tile.z, snapshot.triangles.size(), count});
    for (const auto& triangle : std::span(layout).first(count))
        snapshot.triangles.push_back({static_cast<std::uint8_t>(triangle.a), static_cast<std::uint8_t>(triangle.b),
                                      static_cast<std::uint8_t>(triangle.c), place_lattice_point(triangle.a, corners),
                                      place_lattice_point(triangle.b, corners),
                                      place_lattice_point(triangle.c, corners)});
}

void append_movement_region(ground_snapshot& result, tile_origin origin, const corner_grid& heights,
                            const region_plane& rows) {
    if (!rows.underlay)
        return;
    for (std::size_t z = 0; z < side; ++z)
        for (std::size_t x = 0; x < side; ++x) {
            const auto index = z * side + x;
            if (cell_value(rows.underlay, index) == 0 || (cell_value(rows.settings, index) & tile_setting::NoDraw) != 0)
                continue;
            const auto corner = z * stride + x;
            append_movement_cell(
                result, {origin.x + static_cast<std::int32_t>(x), origin.z + static_cast<std::int32_t>(z), 0},
                {cell_value(rows.overlay_shape, index), cell_value(rows.overlay_rotation, index)},
                cell_value(rows.overlay, index),
                {heights[corner], heights[corner + 1], heights[corner + stride], heights[corner + stride + 1]},
                origin.metres_per_tile);
        }
}

void append_fingerprint(digest_rows& digest, ground_snapshot& result) {
    std::ranges::sort(result.cells, {}, [](const movement_cell& cell) { return std::pair(cell.z, cell.x); });
    for (const auto& cell : result.cells)
        for (const auto& triangle : std::span(result.triangles).subspan(cell.first, cell.count)) {
            const auto y_bits = [](vec3 point) { return std::bit_cast<std::int32_t>(point.y); };
            digest.row(cell.x, '/', cell.z, '/', triangle.a, '/', triangle.b, '/', triangle.c, '/',
                       y_bits(triangle.first), '/', y_bits(triangle.second), '/', y_bits(triangle.third));
        }
}

} // namespace

ground_snapshot_size count_ground_snapshot(const version& world) {
    const auto view = product_view_of(world, product_need::world);
    ground_snapshot_size size{};
    for (const auto region : view.order) {
        const auto origin = region_origin(view, region);
        if (!far_edge(origin.x, region_edge) || !far_edge(origin.z, region_edge))
            continue;
        const auto region_size = count_drawn_region(view.resident(region_of(origin.x, origin.z)));
        size.cells += region_size.cells;
        size.triangles += region_size.triangles;
    }
    return size;
}

ground_snapshot capture_ground(const fp::FpScope& scope, const version& world, bool content_id,
                               product_outcome& outcome) {
    ground_snapshot result;
    const auto view = product_view_of(world, product_need::world);
    const auto regions = ordered_regions(view);
    const auto initial_cells = std::min<std::size_t>(regions.size(), 64) * side * side;
    result.cells.reserve(initial_cells);
    result.triangles.reserve(initial_cells * 2U);
    digest_rows fingerprint, identity;
    const auto size_bits = std::bit_cast<std::uint32_t>(view.geometry.tile_size);
    fingerprint.append("drawn-ground-v1/");
    fingerprint.bits(size_bits);
    fingerprint.append('\n');
    identity.bits(size_bits);
    identity.append('\n');
    const region_plane empty;
    for (const auto region : regions) {
        fingerprint.row("region/", region.rx, '/', region.rz);
        if (content_id)
            identity.row(region.rx, '/', region.rz);
        const auto origin = region_origin(view, region);
        if (far_edge(origin.x, region_edge) && far_edge(origin.z, region_edge)) {
            corner_grid heights;
            read_corner_rectangle(scope, view, {origin.x, origin.z, 0}, stride, heights, outcome);
            if (outcome.failed())
                return {};
            const auto [low, high] = std::ranges::minmax(heights);
            result.min_y = std::min(result.min_y, static_cast<float>(low) * 0.01F);
            result.max_y = std::max(result.max_y, static_cast<float>(high) * 0.01F);
            const auto* home = view.resident(region_of(origin.x, origin.z));
            const auto* rows = home ? plane_at(*home, 0, outcome) : &empty;
            if (outcome.failed())
                return {};
            append_movement_region(result, origin, heights, *rows);
            if (content_id)
                append_content_tiles(identity, heights, *rows);
        }
        if (content_id)
            append_content_objects(identity, *view.resident(region));
    }
    const float infinity = std::numeric_limits<float>::infinity();
    result.min_y = std::nextafter(result.min_y, -infinity);
    result.max_y = std::nextafter(result.max_y, infinity);
    append_fingerprint(fingerprint, result);
    result.fingerprint = fingerprint.finish();
    result.content_id = identity.finish();
    return result;
}

} // namespace khaoz::worlddata::tiles
