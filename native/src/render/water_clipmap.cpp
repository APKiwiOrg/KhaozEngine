#include "water_clipmap.hpp"

#include <cstdlib>
#include <limits>

namespace khaoz::render {
namespace {

constexpr int32_t minimum_ring_cells = 8;
constexpr int32_t maximum_ring_cells = 256;
constexpr float minimum_cell = 1e-4F;

float clamped(float value, std::span<const float, 2> range) noexcept {
    if (value < range[0])
        return range[0];
    return value > range[1] ? range[1] : value;
}

// .NET turns NaN into zero and stops at the ends of the integer range.
int64_t to_integer(float value) noexcept {
    constexpr float limit = 0x1p63F;
    if (std::isnan(value))
        return 0;
    if (value >= limit)
        return std::numeric_limits<int64_t>::max();
    return value < -limit ? std::numeric_limits<int64_t>::min() : static_cast<int64_t>(value);
}

float cell_at(float base, uint32_t level) noexcept { return base * static_cast<float>(1U << level); }

// Twice the cell, so a ring always starts on the lattice of the next ring out.
float snap_step(float cell) noexcept { return 2.0F * cell; }

struct ring_axis {
    float origin;
    float cell;
    int32_t half;
    std::array<float, 2> plane;

    [[nodiscard]] float line(int32_t index) const noexcept {
        return clamped(origin + static_cast<float>(index - half) * cell, plane);
    }
};

struct ring_vertex_index {
    int32_t x;
    int32_t z;
};

struct ring_layout {
    ring_axis x;
    ring_axis z;
    float height;
    float geomorph_band;
    bool has_coarser;

    [[nodiscard]] float morph(ring_vertex_index at) const noexcept {
        const int32_t half = x.half;
        const int32_t radius = std::max(std::abs(at.x - half), std::abs(at.z - half));
        if (radius >= half)
            return 1.0F;
        constexpr std::array unit{0.0F, 1.0F};
        const float band = clamped(geomorph_band, unit);
        if (band <= 0.0F)
            return 0.0F;
        const auto edge = static_cast<float>(half);
        const float inner = edge * (1.0F - band);
        return clamped((static_cast<float>(radius) - inner) / (edge - inner), unit);
    }

    [[nodiscard]] water_clipmap_vertex vertex(ring_vertex_index at) const noexcept {
        water_clipmap_vertex result{{x.line(at.x), height, z.line(at.z)}, {}, x.cell, 0.0F};
        if (!has_coarser)
            return result;
        result.morph = morph(at);
        if (!(result.morph > 0.0F))
            return result;
        const int32_t step_x = at.x % 2;
        // The centre of a coarse quad lies on the diagonal its two triangles share, which falls as x rises.
        const int32_t step_z = (at.z % 2) * (step_x != 0 ? -1 : 1);
        if (step_x != 0 || step_z != 0) {
            const std::array nodes_x{x.line(at.x - step_x), x.line(at.x + step_x)};
            const std::array nodes_z{z.line(at.z - step_z), z.line(at.z + step_z)};
            result.coarse = {(nodes_x[1] - nodes_x[0]) * 0.5F, (nodes_z[1] - nodes_z[0]) * 0.5F};
            const int32_t last = x.half * 2;
            // The outer edge moves onto the segment the next ring draws, which closes the seam.
            if (at.x == 0 || at.x == last || at.z == 0 || at.z == last) {
                result.position[0] = (nodes_x[0] + nodes_x[1]) * 0.5F;
                result.position[2] = (nodes_z[0] + nodes_z[1]) * 0.5F;
            }
        }
        const float coarse_cell = x.cell * 2.0F;
        result.cell = result.morph >= 1.0F ? coarse_cell : x.cell + (coarse_cell - x.cell) * result.morph;
        return result;
    }
};

// Where the ring inside starts, in this ring's cells.
int64_t hole_start(const ring_axis& ring, float inner_origin) noexcept {
    const int64_t cells = int64_t{ring.half} * 2;
    const auto offset = to_integer(std::round((inner_origin - ring.origin) / ring.cell));
    const auto start = ring.half + std::clamp(offset, -cells, cells) - ring.half / 2;
    // Past the precision of a float the hole would leave the ring, and the slice has no room for the extra quads.
    return std::clamp<int64_t>(start, 0, ring.half);
}

} // namespace

void water_clipmap_extent::hold(const water_clipmap_extent& slice) noexcept {
    vertices = std::max(vertices, slice.vertices);
    indices = std::max(indices, slice.indices);
}

uint32_t water_clipmap_extent::most_planes() const noexcept {
    constexpr uint64_t limit = std::numeric_limits<uint32_t>::max();
    const auto bytes =
        std::max(vertices * uint64_t{sizeof(water_clipmap_vertex)}, indices * uint64_t{sizeof(uint32_t)});
    return static_cast<uint32_t>(limit / std::max(bytes, uint64_t{1}));
}

water_clipmap_shape::water_clipmap_shape(const khaoz_render_water_settings& settings) noexcept
    : cell(managed_max(settings.clipmap_cell_size, minimum_cell)),
      ring_cells(
          static_cast<uint32_t>(std::clamp(settings.clipmap_ring_cells, minimum_ring_cells, maximum_ring_cells)) & ~3U),
      geomorph_band(settings.clipmap_geomorph_band) {}

bool water_clipmap_shape::operator==(const water_clipmap_shape& other) const noexcept {
    return managed_equal(cell, other.cell) && ring_cells == other.ring_cells &&
           managed_equal(geomorph_band, other.geomorph_band);
}

water_clipmap_extent water_clipmap_shape::slice(uint32_t levels) const noexcept {
    const uint32_t quads = ring_cells * ring_cells;
    return {1, levels * (ring_cells + 1) * (ring_cells + 1), (quads + (levels - 1) * (quads - quads / 4)) * 6};
}

water_clipmap_grid::water_clipmap_grid(const water_clipmap_shape& shared, const khaoz_render_water_plane& plane,
                                       const water_clipmap_viewpoint& view) noexcept
    : shape(shared), levels(plane.clipmap_levels),
      center(frame_vec3{plane.center[0], plane.center[1], plane.center[2]} + view.render_origin),
      half_extents{plane.half_extents[0], plane.half_extents[1]}, render_origin(view.render_origin) {
    const auto eye = view.eye + view.render_origin;
    const auto focus = [&](std::size_t axis, float half) {
        return clamped(eye[axis], std::array{center[axis] - half, center[axis] + half});
    };
    const float x = focus(0, half_extents[0]);
    const float z = focus(2, half_extents[1]);
    for (uint32_t level = 0; level < levels; ++level) {
        const float step = snap_step(cell_at(shape.cell, level));
        snap_x[level] = to_integer(std::round(x / step));
        snap_z[level] = to_integer(std::round(z / step));
    }
}

bool water_clipmap_grid::operator==(const water_clipmap_grid& other) const noexcept {
    return shape == other.shape && levels == other.levels && std::ranges::equal(center, other.center, managed_equal) &&
           std::ranges::equal(half_extents, other.half_extents, managed_equal) &&
           std::ranges::equal(render_origin, other.render_origin, managed_equal) && snap_x == other.snap_x &&
           snap_z == other.snap_z;
}

void water_clipmap_grid::append_to(std::vector<water_clipmap_vertex>& vertices, std::vector<uint32_t>& indices) const {
    const auto size = slice();
    vertices.reserve(vertices.size() + size.vertices);
    indices.reserve(indices.size() + size.indices);
    const auto cells = static_cast<int32_t>(shape.ring_cells);
    const auto side = shape.ring_cells + 1;
    // A snapped origin is exact in a float where a vertex far out is not, so the origins are reduced and never a
    // vertex.
    const auto relative = center - render_origin;
    const auto axis = [&](std::size_t lane, float half, int64_t snap, float cell) {
        return ring_axis{static_cast<float>(snap) * snap_step(cell) - render_origin.at(lane),
                         cell,
                         cells / 2,
                         {relative.at(lane) - half, relative.at(lane) + half}};
    };

    std::optional<ring_layout> inner;
    for (uint32_t level = 0; level < levels; ++level) {
        const float cell = cell_at(shape.cell, level);
        const ring_layout ring{axis(0, half_extents[0], snap_x.at(level), cell),
                               axis(2, half_extents[1], snap_z.at(level), cell), relative[1], shape.geomorph_band,
                               level + 1 < levels};
        for (int32_t z = 0; z <= cells; ++z)
            for (int32_t x = 0; x <= cells; ++x)
                vertices.push_back(ring.vertex({x, z}));

        const int64_t hole = inner ? cells / 2 : 0;
        const int64_t hole_x = inner ? hole_start(ring.x, inner->x.origin) : 0;
        const int64_t hole_z = inner ? hole_start(ring.z, inner->z.origin) : 0;
        const uint32_t first = level * side * side;
        for (int32_t z = 0; z < cells; ++z)
            for (int32_t x = 0; x < cells; ++x) {
                if (x >= hole_x && x < hole_x + hole && z >= hole_z && z < hole_z + hole)
                    continue;
                const uint32_t corner = first + static_cast<uint32_t>(z) * side + static_cast<uint32_t>(x);
                const uint32_t below = corner + side;
                indices.insert(indices.end(), {corner, below, corner + 1, corner + 1, below, below + 1});
            }
        inner = ring;
    }
}

bool water_clipmap_slices::fit(const water_clipmap_extent& needed) {
    if (needed.planes <= extent_.planes && needed.vertices <= extent_.vertices && needed.indices <= extent_.indices)
        return false;
    extent_.planes = needed.planes;
    extent_.hold(needed);
    if (extent_.planes > extent_.most_planes())
        extent_ = needed;
    grids_.assign(extent_.planes, std::nullopt);
    return true;
}

bool water_clipmap_slices::take(uint32_t plane, const water_clipmap_grid& grid) {
    auto& held = grids_.at(plane);
    if (held == grid)
        return false;
    held = grid;
    return true;
}

} // namespace khaoz::render
