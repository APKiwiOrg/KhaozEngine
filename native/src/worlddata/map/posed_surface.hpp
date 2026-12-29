#pragma once

#include "resource_pose.hpp"

#include <array>
#include <cstddef>
#include <memory_resource>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct map_effective_view;
using cell_polygon = std::array<exact_xz, 4>;
using surface_triangle = std::array<exact_point, 3>;

struct turned_location {
    double x;
    double z;
};

struct surface_cells {
    std::array<lattice_cell, 9> cells;
    std::size_t count = 0;

    [[nodiscard]] std::span<const lattice_cell> data() const noexcept { return std::span(cells).first(count); }
};

/// The original patch outlives this patch, which borrows its topology and paint.
class posed_patch {
  public:
    posed_patch(posed_patch&&) noexcept = default;
    posed_patch& operator=(posed_patch&&) = delete;

    [[nodiscard]] const ground_shape_view& data() const noexcept { return view_; }

  private:
    friend lattice_result<std::optional<posed_patch>> transform_patch(const fp::FpScope&, const ground_shape_view&,
                                                                      const resource_pose*,
                                                                      std::pmr::memory_resource&) noexcept;

    posed_patch(const ground_shape_view& local, std::pmr::memory_resource& memory)
        : vertices_(&memory), offsets_(&memory), faces_(&memory), view_(local) {}

    std::pmr::vector<exact_point> vertices_;
    std::pmr::vector<float3> offsets_;
    std::pmr::vector<ground_face> faces_;
    ground_shape_view view_;
};

/// A missing pose or an empty patch returns an empty optional so the caller can keep its original shape.
[[nodiscard]] lattice_result<std::optional<posed_patch>>
transform_patch(const fp::FpScope& scope, const ground_shape_view& local, const resource_pose* pose,
                std::pmr::memory_resource& memory = *std::pmr::get_default_resource()) noexcept;
[[nodiscard]] lattice_result<float3> surface_normal(const fp::FpScope& scope,
                                                    const surface_triangle& triangle) noexcept;

[[nodiscard]] lattice_result<exact_xz> surface_vertex(const fp::FpScope& scope, const ground_frame& frame,
                                                      const resource_pose* pose, lattice_address address) noexcept;
[[nodiscard]] lattice_result<cell_polygon> surface_cell_polygon(const fp::FpScope& scope, const ground_frame& frame,
                                                                const resource_pose* pose, patch_key_view key,
                                                                std::int32_t slot) noexcept;
[[nodiscard]] turned_location turn_back(const fp::FpScope& scope, const ground_frame& frame,
                                        const effective_transform& pose, exact_xz world) noexcept;
[[nodiscard]] bool turned_cell_proof(const fp::FpScope& scope, const ground_frame& frame,
                                     const effective_transform& pose, turned_location location) noexcept;
[[nodiscard]] lattice_result<lattice_rect> surface_cell_range(const fp::FpScope& scope, const ground_frame& frame,
                                                              const resource_pose* pose, exact_xz minimum,
                                                              exact_xz maximum) noexcept;
[[nodiscard]] lattice_result<surface_cells> surface_cell_candidates(const fp::FpScope& scope, const ground_frame& frame,
                                                                    const resource_pose* pose, std::string_view surface,
                                                                    exact_xz world,
                                                                    const map_effective_view* reads = nullptr) noexcept;
[[nodiscard]] bool surface_contains(const fp::FpScope& scope, std::span<const exact_xz> polygon, exact_xz point,
                                    bool half_open = false) noexcept;

[[nodiscard]] lattice_result<exact_value> posed_legacy_height(const fp::FpScope& scope, const validated_ground& patch,
                                                              const resource_pose& pose, std::int32_t slot,
                                                              exact_xz point) noexcept;
[[nodiscard]] lattice_result<std::optional<exact_value>>
surface_span_height(const fp::FpScope& scope, const ground_shape_view& local, const resource_pose* pose,
                    std::int32_t slot, exact_xz point, std::int64_t offset_units) noexcept;

} // namespace khaoz::worlddata::map
