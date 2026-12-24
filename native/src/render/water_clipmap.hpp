#pragma once

#include "frame_math.hpp"
#include "khaoz/khaoz_render.h"

#include <optional>
#include <vector>

namespace khaoz::render {

struct water_clipmap_vertex {
    frame_vec3 position;
    // Half the step between the two nodes of the next ring this vertex sits between.
    std::array<float, 2> coarse;
    float cell;
    float morph;

    bool operator==(const water_clipmap_vertex&) const = default;
};

static_assert(sizeof(water_clipmap_vertex) == KHAOZ_RENDER_WATER_CLIPMAP_VERTEX_BYTES);

// How many planes the clipmap buffers hold, and the vertices and indices each plane's slice has room for.
struct water_clipmap_extent {
    uint32_t planes{};
    uint32_t vertices{};
    uint32_t indices{};

    // Makes room for another plane's grid.
    void hold(const water_clipmap_extent& slice) noexcept;
    // How many slices of this size a 32-bit buffer size can name.
    [[nodiscard]] uint32_t most_planes() const noexcept;
    bool operator==(const water_clipmap_extent&) const = default;
};

// The clipmap values every plane of a view shares.
struct water_clipmap_shape {
    float cell{};
    uint32_t ring_cells{};
    float geomorph_band{};

    explicit water_clipmap_shape(const khaoz_render_water_settings& settings) noexcept;
    [[nodiscard]] water_clipmap_extent slice(uint32_t levels) const noexcept;
    // A NaN equals itself, or its grid would be built again on every frame.
    bool operator==(const water_clipmap_shape& other) const noexcept;
};

struct water_clipmap_viewpoint {
    frame_vec3 eye; // Relative to the render origin.
    frame_vec3 render_origin;
};

using water_clipmap_snaps = std::array<int64_t, KHAOZ_RENDER_WATER_CLIPMAP_MAX_LEVELS>;

// Everything one plane's grid depends on. The centre and the snaps are absolute, so a moved origin moves no ring.
struct water_clipmap_grid {
    water_clipmap_shape shape;
    uint32_t levels{};
    frame_vec3 center{};
    std::array<float, 2> half_extents{};
    frame_vec3 render_origin{};
    water_clipmap_snaps snap_x{};
    water_clipmap_snaps snap_z{};

    // The plane's centre is relative to the render origin.
    water_clipmap_grid(const water_clipmap_shape& shared, const khaoz_render_water_plane& plane,
                       const water_clipmap_viewpoint& view) noexcept;
    [[nodiscard]] water_clipmap_extent slice() const noexcept { return shape.slice(levels); }
    void append_to(std::vector<water_clipmap_vertex>& vertices, std::vector<uint32_t>& indices) const;
    bool operator==(const water_clipmap_grid& other) const noexcept;
};

// Which grid each queued plane's slice of the clipmap buffers holds.
class water_clipmap_slices {
  public:
    // Returns whether the planes need new buffers, which hold no grid yet. A slice never shrinks.
    bool fit(const water_clipmap_extent& needed);
    // Returns whether the plane's slice held another grid, so this one has to be built.
    bool take(uint32_t plane, const water_clipmap_grid& grid);
    void forget(uint32_t plane) noexcept { grids_[plane].reset(); }
    [[nodiscard]] const water_clipmap_extent& extent() const noexcept { return extent_; }

  private:
    water_clipmap_extent extent_;
    std::vector<std::optional<water_clipmap_grid>> grids_;
};

} // namespace khaoz::render
