#include "ground_triangles.hpp"

#include "common/fp_scope.hpp"
#include "ground_lattice.hpp"

#include <array>
#include <bit>
#include <cstddef>
#include <cstdlib>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using enum lattice_point;

/// One corner cut, named from the corner it takes off.
struct corner_fan {
    lattice_point corner, along_x, along_z, opposite, mid_x, mid_z;
};
constexpr std::array<corner_fan, 4> corner_fans{{
    {Sw, Se, Nw, Ne, MidS, MidW},
    {Nw, Ne, Sw, Se, MidN, MidW},
    {Ne, Nw, Se, Sw, MidN, MidE},
    {Se, Sw, Ne, Nw, MidS, MidE},
}};

std::uint32_t cut_corner(cell_cut cut, std::span<lattice_triangle, 4> into) noexcept {
    const auto turn = cut.raw_rotation & 3U;
    const auto [corner, along_x, along_z, opposite, mid_x, mid_z] = corner_fans[turn];
    const bool quarter = cut.shape == tile_cut::CornerQuarter;
    into[0] = {corner, mid_x, mid_z, quarter};
    into[1] = {mid_x, along_x, opposite, !quarter};
    into[2] = {mid_x, opposite, along_z, !quarter};
    into[3] = {mid_x, along_z, mid_z, !quarter};
    // An odd turn mirrors the fan, which reverses its winding.
    if (turn % 2 != 0)
        for (auto& triangle : into)
            std::swap(triangle.b, triangle.c);
    return 4;
}

std::int32_t wrap_subtract(std::int32_t left, std::int32_t right) noexcept {
    return std::bit_cast<std::int32_t>(static_cast<std::uint32_t>(left) - static_cast<std::uint32_t>(right));
}

vec3 place_corner(const fp::FpScope& scope, tile_coord corner, float height_metres, tile_origin origin) noexcept {
    const auto east = static_cast<float>(wrap_subtract(corner.x, origin.x));
    const auto north = static_cast<float>(wrap_subtract(corner.z, origin.z));
    return {tile_to_world_x(scope, east, origin.metres_per_tile), height_metres,
            tile_to_world_z(scope, north, origin.metres_per_tile)};
}

/// Resolves a label from the positions of its ends. A corner is taken as it stands, so tiles that share it agree.
template <class Corner> vec3 place_point(lattice_point point, Corner corner) {
    const auto [first, second] = ends_of(point);
    const vec3 a = corner(first);
    if (first == second)
        return a;
    const vec3 b = corner(second);
    return {(a.x + b.x) * 0.5F, (a.y + b.y) * 0.5F, (a.z + b.z) * 0.5F};
}

} // namespace

lattice_ends ends_of(lattice_point point) noexcept {
    switch (point) {
    case MidS:
        return {Sw, Se};
    case MidE:
        return {Se, Ne};
    case MidN:
        return {Nw, Ne};
    case MidW:
        return {Sw, Nw};
    case Sw:
    case Se:
    case Nw:
    case Ne:
        break;
    }
    return {point, point};
}

vec3 place_lattice_point(lattice_point point, const std::array<vec3, 4>& corners) noexcept {
    return place_point(point, [&](lattice_point corner) { return corners[static_cast<std::size_t>(corner)]; });
}

tile_coord corner_tile(tile_coord tile, lattice_point corner) noexcept {
    const bool east = corner == Se || corner == Ne, north = corner == Nw || corner == Ne;
    return {wrap_add(tile.x, east ? 1 : 0), wrap_add(tile.z, north ? 1 : 0), tile.plane};
}

tile_shape read_tile_shape(const fp::FpScope& scope, const product_view& view, tile_coord tile,
                           product_outcome& outcome) {
    tile_shape shape{};
    auto& corners = shape.corners;
    for (const auto corner : {Sw, Se, Nw, Ne})
        corners.at(static_cast<std::size_t>(corner)) = legacy_corner(scope, view, corner_tile(tile, corner), outcome);
    shape.authored.shape = tile_value(view, tile, overlay_shape_layer, outcome);
    shape.authored.raw_rotation = tile_value(view, tile, overlay_rotation_layer, outcome);
    shape.split_sw_ne = split_sw_ne(
        {corners[0].height_cm, corners[1].height_cm, corners[2].height_cm, corners[3].height_cm}, shape.authored);
    return shape;
}

bool split_sw_ne(corner_heights_cm corners, cell_cut authored) noexcept {
    if (authored.shape == tile_cut::DiagonalHalf)
        return authored.raw_rotation % 2 == 0;
    return std::abs(corners.sw - corners.ne) <= std::abs(corners.se - corners.nw);
}

constexpr bool corner_cut(std::uint8_t shape) noexcept {
    return shape == tile_cut::CornerQuarter || shape == tile_cut::CornerThreeQuarter;
}

std::uint32_t triangulate(cell_cut cut, bool sw_ne, std::span<lattice_triangle, 4> into) noexcept {
    if (corner_cut(cut.shape))
        return cut_corner(cut, into);
    const bool whole = cut.shape != tile_cut::DiagonalHalf;
    const bool first = (cut.raw_rotation & 3U) == (sw_ne ? 2U : 3U);
    into[0] = {Sw, Se, sw_ne ? Ne : Nw, whole || first};
    into[1] = {sw_ne ? Sw : Se, Ne, Nw, whole || !first};
    return 2;
}

drawn_region_size count_drawn_region(const region_block* home) {
    if (!home)
        return {};
    constexpr auto tiles = static_cast<std::uint32_t>(region_edge * region_edge);
    if (home->planes.empty())
        return {tiles, tiles * 4U};
    const auto& plane = home->planes.front();
    if (!plane.underlay)
        return {};
    const auto short_layer = [tiles](const auto& values) { return values && values->size() < tiles; };
    // A malformed layer gets a conservative bound so evaluation reports the original failure in order.
    if (short_layer(plane.underlay) || short_layer(plane.settings) || short_layer(plane.overlay) ||
        short_layer(plane.overlay_shape))
        return {tiles, tiles * 4U};
    drawn_region_size size{};
    for (std::size_t index = 0; index < tiles; ++index) {
        if ((*plane.underlay)[index] == 0 || (plane.settings && ((*plane.settings)[index] & tile_setting::NoDraw)))
            continue;
        ++size.cells;
        size.triangles += plane.overlay && (*plane.overlay)[index] != 0 && plane.overlay_shape &&
                                  corner_cut((*plane.overlay_shape)[index])
                              ? 4U
                              : 2U;
    }
    return size;
}

bool is_drawable(const product_view& view, tile_coord tile, product_outcome& outcome) {
    return tile_value(view, tile, underlay_layer, outcome) != 0 &&
           (tile_value(view, tile, settings_layer, outcome) & tile_setting::NoDraw) == 0 && !outcome.failed();
}

cell_desc describe_ground(const fp::FpScope& scope, const product_view& view, tile_coord tile, bool include_no_draw,
                          tile_origin origin, std::span<ground_triangle, 4> into, product_outcome& outcome) {
    cell_desc cell{};
    cell.underlay = tile_value(view, tile, underlay_layer, outcome);
    if (cell.underlay == 0)
        return cell;
    if (!include_no_draw) {
        cell.settings = tile_value(view, tile, settings_layer, outcome);
        if ((cell.settings & tile_setting::NoDraw) != 0)
            return cell;
    }

    const auto shape = read_tile_shape(scope, view, tile, outcome);
    cell.authored_shape = shape.authored.shape;
    cell.raw_rotation = shape.authored.raw_rotation;
    cell.overlay = tile_value(view, tile, overlay_layer, outcome);
    if (outcome.failed())
        return {};

    cell.split_sw_ne = shape.split_sw_ne;
    cell.effective_cut = cell.overlay == 0 ? tile_cut::Full : cell.authored_shape;
    std::array<lattice_triangle, 4> triangles{};
    cell.triangle_count = triangulate({cell.effective_cut, cell.raw_rotation}, cell.split_sw_ne, triangles);
    cell.drawable = true;

    const auto vertex = [&](lattice_point label) {
        return ground_vertex{label, place_point(label, [&](lattice_point corner) {
                                 const auto metres = shape.corners.at(static_cast<std::size_t>(corner)).height_metres;
                                 return place_corner(scope, corner_tile(tile, corner), metres, origin);
                             })};
    };
    for (std::uint32_t ordinal = 0; ordinal < cell.triangle_count; ++ordinal) {
        const auto& cut = triangles.at(ordinal);
        into[ordinal] = {vertex(cut.a), vertex(cut.b), vertex(cut.c), cut.overlay, tile, ordinal};
    }
    return cell;
}

cell_desc describe_ground(const fp::FpScope& scope, const version& snapshot, tile_coord tile, bool include_no_draw,
                          std::span<ground_triangle, 4> into, product_outcome& outcome) {
    const auto view = product_view_of(snapshot, product_need::world);
    const auto origin = region_origin(view, region_of(tile.x, tile.z));
    return describe_ground(scope, view, tile, include_no_draw, origin, into, outcome);
}

vec3 locate_lattice_point(const fp::FpScope& scope, const product_view& view, tile_coord tile, lattice_point point,
                          tile_origin origin, product_outcome& outcome) {
    const auto position = place_point(point, [&](lattice_point corner) {
        const auto at = corner_tile(tile, corner);
        return place_corner(scope, at, legacy_corner(scope, view, at, outcome).height_metres, origin);
    });
    return outcome.failed() ? vec3{} : position;
}

vec3 lattice_position(const fp::FpScope& scope, const version& snapshot, tile_coord tile, lattice_point point,
                      tile_origin origin) {
    product_outcome outcome;
    const auto view = product_view_of(snapshot, product_need::world);
    const auto position = locate_lattice_point(scope, view, tile, point, origin, outcome);
    if (outcome.failed())
        throw std::out_of_range("A corner of the lattice point cannot be read");
    return position;
}

} // namespace khaoz::worlddata::tiles
