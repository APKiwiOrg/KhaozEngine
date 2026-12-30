#pragma once

#include "plant_chunk_view.hpp"
#include "plant_slot_index.hpp"

#include "ground_shape.hpp"
#include "resource_pose.hpp"

#include <map>
#include <optional>
#include <vector>

namespace khaoz::worlddata::map {

struct plant_exact_rect {
    exact_xz minimum;
    exact_xz maximum;
};

/// MapSurfaceScope.WorldRectangle. Nothing when a bound has no exact value.
[[nodiscard]] std::optional<plant_exact_rect> plant_acquired(const space_scope& scope) noexcept;

/// MapFoliageNormals.Metres: one authored height in binary32 metres.
[[nodiscard]] std::optional<float> plant_metres(const ground_frame& frame, std::int32_t units) noexcept;

/// MapFoliageLattice: the corner lattice of one surface inside the acquisition, each slot and normal read once.
class plant_lattice {
  public:
    plant_lattice(const map_effective_view& view, const effective_surface& surface, float boundary_height);
    void prepare_patch(std::span<const std::uint64_t> vertices, lattice_cell origin);

    /// Nothing when a height it reads is refused, which error() names.
    [[nodiscard]] std::optional<float3> normal(const fp::FpScope& scope, std::int64_t x, std::int64_t z);
    [[nodiscard]] plant_status error() const noexcept { return error_; }
    [[nodiscard]] const auto& slots() const noexcept { return slots_; }

  private:
    [[nodiscard]] std::optional<float> height(const fp::FpScope& scope, std::int64_t x, std::int64_t z);
    [[nodiscard]] std::optional<const surface_patch*> patch(const fp::FpScope& scope, std::int64_t slot_x,
                                                            std::int64_t slot_z, const lattice_address& corner);
    [[nodiscard]] bool in_scope(const fp::FpScope& scope, const lattice_address& corner);

    const map_effective_view* view_;
    const effective_surface* surface_;
    std::optional<resource_pose> pose_;
    float boundary_;
    float span_ = 0;
    lattice_cell vertex_origin_{};
    plant_slot_index vertices_;
    std::map<std::pair<std::int64_t, std::int64_t>, const surface_patch*> slots_;
    std::vector<std::optional<float3>> normals_;
    plant_status error_ = plant_status::complete;
};

struct plant_cell_corners {
    float sw;
    float se;
    float nw;
    float ne;
    float3 sw_normal;
    float3 se_normal;
    float3 nw_normal;
    float3 ne_normal;
};

struct plant_ground_point {
    float height;
    float3 normal;
    std::uint8_t parent;
};

/// MapFoliageNormals.Ground. Nothing when no triangle of the cell covers the point.
[[nodiscard]] std::optional<plant_ground_point> plant_ground_at(const fp::FpScope& scope,
                                                                const plant_cell_corners& corners,
                                                                const surface_cell& cell, bool split, float fx,
                                                                float fz) noexcept;

} // namespace khaoz::worlddata::map
