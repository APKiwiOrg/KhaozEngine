#pragma once

#include "ground_legacy.hpp"
#include "plant_normals.hpp"
#include "plant_paint.hpp"
#include "plant_pose_geometry.hpp"
#include "plant_slot_index.hpp"
#include "plant_space.hpp"

#include <optional>
#include <utility>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

/// MapFoliageSurfacePoint.
struct plant_surface_point {
    plant_status status = plant_status::complete;
    plant_reason reason = plant_reason::outside_domain;
    std::optional<std::string_view> owner;
    std::optional<std::string_view> space;
    std::optional<plant_face> face;
    float height = 0;
    float3 normal{0.0F, 1.0F, 0.0F};
    float density = 0;
    std::uint16_t material = 0;
    std::optional<refusal_reason> refusal{};
};

[[nodiscard]] plant_surface_point plant_refused(plant_failure failure) noexcept;

/// The support grids of one chunk, MapPreparedFoliageSupport. Unchangeable once prepared.
class plant_ground {
  public:
    /// Or the status every point of the chunk would report.
    [[nodiscard]] static std::variant<plant_ground, plant_failure> prepare(const fp::FpScope& scope,
                                                                           const plant_chunk_view& chunk,
                                                                           bool cache_cells = true,
                                                                           plant_work* work = nullptr) noexcept;

    /// MapPreparedFoliageSupport.Sample for a point of the chunk. Views in the answer end with this object.
    [[nodiscard]] plant_surface_point sample(const fp::FpScope& scope, float x, float z,
                                             plant_worker& worker) const noexcept;
    [[nodiscard]] std::variant<bool, plant_status> indoor(std::string_view space) const { return space_.indoor(space); }

  private:
    friend class plant_clearance;

    struct cell {
        plant_cell_corners corners;
        surface_cell data;
        std::uint32_t patch;
        std::uint16_t slot_cell;
        bool split;
        bool fallback;
    };
    struct patch {
        ground_shape shape;
        std::optional<posed_patch> placed;
        /// Empty without world paint, when the paint of the shape holds.
        std::vector<paint_coverage> paint;
        plant_slot_index cells;

        [[nodiscard]] const ground_shape_view& world() const noexcept { return placed ? placed->data() : shape.data(); }
    };
    struct grid {
        const effective_surface* surface;
        plant_grid_coordinates coordinates;
        lattice_rect cells;
        std::vector<cell> rows;
        std::vector<patch> patches;
        std::optional<plant_cell_cache> proved;
        [[nodiscard]] plant_cell_probe probe(exact_xz point) const noexcept;
        [[nodiscard]] bool meets_binding_band(const fp::FpScope& scope, const foliage::binding& binding) const;

        /// The packed row of a cell that stands, empty without one.
        [[nodiscard]] std::optional<std::size_t> find(std::int64_t column, std::int64_t row) const noexcept;
    };
    struct builder;

    plant_ground(const plant_chunk_view& chunk, std::vector<grid> grids, plant_space space,
                 plant_materials materials) noexcept
        : chunk_(&chunk), grids_(std::move(grids)), space_(std::move(space)), materials_(std::move(materials)) {}
    [[nodiscard]] plant_surface_point decide(const fp::FpScope& scope, float_xz world, float density,
                                             plant_worker& worker) const;

    const plant_chunk_view* chunk_;
    std::vector<grid> grids_;
    plant_space space_;
    plant_materials materials_;
};

} // namespace khaoz::worlddata::map
