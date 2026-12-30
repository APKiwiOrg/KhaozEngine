#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/worlddata/tiles_mesh.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render::producers {

/// The square world XZ window of an interior field, as InteriorWindow.
struct interior_window {
    float min_x, min_z, cell_metres;
    std::int32_t cells;
};

/// The vertical code of an interior field, as InteriorEncoding.
struct interior_encoding {
    float base_y, step_y;
};

/// One roof triangle with its three corners in world metres.
using roof_triangle = std::array<std::array<float, 3>, 3>;

/// A mesh and its placement, summed as Vector3.Transform of the caller's runtime sums it. No mesh is no roof.
struct placed_roof {
    const worlddata::tiles::clearance_mesh* mesh = nullptr;
    std::array<float, 16> to_world{};
    bool fused = false;

    [[nodiscard]] std::array<float, 3> place(const worlddata::tiles::vec3& local) const noexcept;
    [[nodiscard]] std::size_t triangle_count() const noexcept { return mesh ? mesh->triangle_count() : 0; }
    [[nodiscard]] roof_triangle triangle(std::size_t ordinal) const noexcept;
};

/// A rectangular room in world metres. Its roofs are elements of a shared list of roof numbers.
struct interior_room {
    float west_x, east_x, north_z, south_z, floor_y, ceiling_y;
    std::uint32_t first_roof, roof_count;
};

struct interior_raster_counts {
    std::int32_t merged_cells, out_of_range_cells;
};

/// A corner of the cell lattice along one axis, as InteriorLattice.Corner gives it.
[[nodiscard]] float window_edge(const fp::FpScope& scope, float minimum, float cell_metres,
                                std::int32_t offset) noexcept;

/// Writes cells squared times four bytes, as InteriorHeightFieldBuilder.Build, once every buffer is allocated.
[[nodiscard]] interior_raster_counts
raster_interiors(const fp::FpScope& scope, const interior_window& window, const interior_encoding& encoding,
                 std::span<const interior_room> rooms, std::span<const std::uint32_t> room_roofs,
                 std::span<const placed_roof> roofs, std::span<std::uint8_t> texels);

} // namespace khaoz::render::producers
