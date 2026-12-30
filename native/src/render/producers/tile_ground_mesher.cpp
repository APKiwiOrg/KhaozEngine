#include "tile_ground_mesher.hpp"

#include "common/fp_scope.hpp"
#include "tile_ground_feather.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <vector>

namespace khaoz::render::producers {
namespace {

namespace tiles = worlddata::tiles;
namespace flag = ground_range_flag;

constexpr std::int32_t coarse_size = 4;

/// A corner's weights lie all on its own corner.
constexpr std::array<std::array<float, 4>, 4> corner_weights{{{1, 0, 0, 0}, {0, 1, 0, 0}, {0, 0, 1, 0}, {0, 0, 0, 1}}};

corner_slots slots_around(tile_ground_source& source, std::int32_t x, std::int32_t z, std::int32_t size) {
    return {source.corner_slot(x, z), source.corner_slot(x + size, z), source.corner_slot(x, z + size),
            source.corner_slot(x + size, z + size)};
}

/// Southwest, southeast, northwest, northeast of a tile or cell.
std::array<ground_point, 4> corners_around(const tile_ground_source& source, std::int32_t x, std::int32_t z,
                                           std::int32_t size, const corner_slots& slots) {
    return {source.point(x, z, slots, corner_weights[0]), source.point(x + size, z, slots, corner_weights[1]),
            source.point(x, z + size, slots, corner_weights[2]),
            source.point(x + size, z + size, slots, corner_weights[3])};
}

/// A corner as it stands, a middle of an edge as the average of its two corners.
ground_point point_at(tiles::lattice_point label, const std::array<ground_point, 4>& corners) noexcept {
    using enum tiles::lattice_point;
    std::size_t first = 0, second = 0;
    switch (label) {
    case Sw:
    case Se:
    case Nw:
    case Ne:
        return corners[static_cast<std::size_t>(label)];
    case MidS:
        second = 1;
        break;
    case MidE:
        first = 1;
        second = 3;
        break;
    case MidN:
        first = 2;
        second = 3;
        break;
    case MidW:
        second = 2;
        break;
    }
    const auto &a = corners[first], &b = corners[second];
    const auto normal = (a.normal + b.normal) * 0.5F;
    ground_point middle{(a.position + b.position) * 0.5F,
                        dot(normal, normal) > 0.0F ? normalize(normal) : xyz{0.0F, 1.0F, 0.0F},
                        a.slots,
                        {},
                        (a.jitter + b.jitter) * 0.5F};
    for (std::size_t lane = 0; lane < 4; ++lane)
        middle.weights[lane] = (a.weights[lane] + b.weights[lane]) * 0.5F;
    return middle;
}

void add_tile(ground_triangles& into, tile_ground_source& source, std::int32_t x, std::int32_t z) {
    const auto& cell = source.cell(x, z);
    std::optional<std::int32_t> overlay_slot;
    if (cell.overlay != 0)
        overlay_slot = source.slot_of(cell.overlay);
    const bool feather = overlay_slot && (cell.settings & tiles::tile_setting::FeatherOverlay) != 0;
    std::optional<overlay_boundary> boundary;
    if (feather)
        boundary.emplace(source, x, z);

    // A full overlay paints every triangle, so the corner materials under it are never asked for.
    const auto slots = cell.effective_cut == tiles::tile_cut::Full && overlay_slot && !feather
                           ? uniform_slots(*overlay_slot)
                           : slots_around(source, x, z, 1);
    const auto corners = corners_around(source, x, z, 1, slots);
    for (const auto& triangle : source.triangles(cell)) {
        const auto a = point_at(triangle.a.label, corners), b = point_at(triangle.b.label, corners),
                   c = point_at(triangle.c.label, corners);
        if (!triangle.overlay || !overlay_slot)
            into.add(vertex_of(a), vertex_of(b), vertex_of(c));
        else if (boundary)
            add_feather(into, *boundary, source.tile_size(), source.feather_width(cell.overlay), *overlay_slot, a, b,
                        c);
        else
            into.add(vertex_of(a, *overlay_slot), vertex_of(b, *overlay_slot), vertex_of(c, *overlay_slot));
    }
}

/// The one underlay that a coarse cell shows, or nothing when its tiles differ or any of them needs full detail.
std::optional<std::uint16_t> surface_of(const tile_ground_source& source, std::int32_t x, std::int32_t z) {
    std::uint16_t surface = 0;
    bool water = false;
    for (std::int32_t dz = 0; dz < coarse_size; ++dz)
        for (std::int32_t dx = 0; dx < coarse_size; ++dx) {
            const auto& cell = source.cell(x + dx, z + dz);
            if (!cell.drawable || (cell.settings & tiles::tile_setting::Bridge) != 0 || cell.overlay != 0 ||
                cell.authored_shape != tiles::tile_cut::Full)
                return std::nullopt;
            const bool wet = source.is_water(cell.underlay);
            if (surface == 0) {
                surface = cell.underlay;
                water = wet;
            } else if (cell.underlay != surface || wet != water) {
                return std::nullopt;
            }
        }
    return surface;
}

/// The sides of a coarse cell that take every tile edge point: the region's border and a different neighbour.
// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The cell's place, then what it shows.
std::uint32_t transitions_of(const tile_ground_source& source, std::int32_t x, std::int32_t z, std::uint16_t surface) {
    const auto differs = [&](std::int32_t near_x, std::int32_t near_z) {
        return surface_of(source, near_x, near_z) != surface;
    };
    std::uint32_t sides = 0;
    if (z == 0 || differs(x, z - coarse_size))
        sides |= flag::south;
    if (x + coarse_size == tile_region_edge || differs(x + coarse_size, z))
        sides |= flag::east;
    if (z + coarse_size == tile_region_edge || differs(x, z + coarse_size))
        sides |= flag::north;
    if (x == 0 || differs(x - coarse_size, z))
        sides |= flag::west;
    return sides;
}

ground_point canonical_point(tile_ground_source& source, std::int32_t x, std::int32_t z) {
    return source.point(x, z, uniform_slots(source.corner_slot(x, z)), corner_weights[0]);
}

// NOLINTNEXTLINE(bugprone-easily-swappable-parameters): The cell's place, then its sides.
void add_transition_cell(ground_triangles& into, tile_ground_source& source, std::int32_t x, std::int32_t z,
                         std::uint32_t sides) {
    std::vector<ground_mesh_vertex> perimeter;
    perimeter.reserve(16);
    const auto add = [&](std::int32_t dx, std::int32_t dz) {
        perimeter.push_back(vertex_of(canonical_point(source, x + dx, z + dz)));
    };
    const auto add_side = [&](std::uint32_t side, auto&& at) {
        if ((sides & side) != 0)
            for (std::int32_t step = 1; step < coarse_size; ++step)
                at(step);
    };
    add(0, 0);
    add_side(flag::south, [&](std::int32_t step) { add(step, 0); });
    add(coarse_size, 0);
    add_side(flag::east, [&](std::int32_t step) { add(coarse_size, step); });
    add(coarse_size, coarse_size);
    add_side(flag::north, [&](std::int32_t step) { add(coarse_size - step, coarse_size); });
    add(0, coarse_size);
    add_side(flag::west, [&](std::int32_t step) { add(0, coarse_size - step); });

    const auto centre = vertex_of(canonical_point(source, x + coarse_size / 2, z + coarse_size / 2));
    for (std::size_t i = 0; i < perimeter.size(); ++i)
        into.add(centre, perimeter[i], perimeter[(i + 1) % perimeter.size()]);
}

void add_whole_cell(ground_triangles& into, tile_ground_source& source, std::int32_t x, std::int32_t z) {
    const auto corners = corners_around(source, x, z, coarse_size, slots_around(source, x, z, coarse_size));
    constexpr tiles::cell_cut whole{tiles::tile_cut::Full, 0};
    const bool sw_ne =
        tiles::split_sw_ne({source.height_cm(x, z), source.height_cm(x + coarse_size, z),
                            source.height_cm(x, z + coarse_size), source.height_cm(x + coarse_size, z + coarse_size)},
                           whole);
    std::array<tiles::lattice_triangle, 4> triangles{};
    const auto count = tiles::triangulate(whole, sw_ne, triangles);
    for (std::uint32_t i = 0; i < count; ++i)
        into.add(vertex_of(point_at(triangles[i].a, corners)), vertex_of(point_at(triangles[i].b, corners)),
                 vertex_of(point_at(triangles[i].c, corners)));
}

std::uint32_t add_coarse_cell(ground_triangles& into, tile_ground_source& source, std::int32_t x, std::int32_t z) {
    if (const auto surface = surface_of(source, x, z)) {
        const auto sides = transitions_of(source, x, z, *surface);
        if (sides == 0)
            add_whole_cell(into, source, x, z);
        else
            add_transition_cell(into, source, x, z, sides);
        return flag::compatible | sides;
    }
    std::uint32_t drawn = 0;
    for (std::int32_t dz = 0; dz < coarse_size; ++dz)
        for (std::int32_t dx = 0; dx < coarse_size; ++dx) {
            if (!source.cell(x + dx, z + dz).drawable)
                continue;
            add_tile(into, source, x + dx, z + dz);
            drawn |= 1U << static_cast<std::uint32_t>(dz * coarse_size + dx);
        }
    return drawn << flag::tile_shift;
}

} // namespace

ground_mesh mesh_tile_ground(const fp::FpScope&, tile_ground_source& source) {
    ground_mesh mesh;
    ground_triangles into(mesh.vertices, source.settings().smooth_normals);
    const std::int32_t step = source.settings().coarse ? coarse_size : 1;
    const auto per_side = static_cast<std::size_t>(tile_region_edge / step);
    mesh.ranges.reserve(per_side * per_side);
    for (std::int32_t z = 0; z < tile_region_edge; z += step)
        for (std::int32_t x = 0; x < tile_region_edge; x += step) {
            const auto first = into.count();
            std::uint32_t flags = 0;
            if (source.settings().coarse) {
                flags = add_coarse_cell(into, source, x, z);
            } else if (source.cell(x, z).drawable) {
                add_tile(into, source, x, z);
                flags = flag::drawn;
            }
            mesh.ranges.push_back({first, into.count() - first, flags});
        }
    return mesh;
}

} // namespace khaoz::render::producers
