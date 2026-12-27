#pragma once

#include "plant_normals.hpp"
#include "plant_paint.hpp"
#include "plant_space.hpp"

#include <optional>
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
};

[[nodiscard]] plant_surface_point plant_refused(plant_status status) noexcept;

/// The support grids of one chunk, MapPreparedFoliageSupport. Unchangeable once prepared.
class plant_ground {
  public:
    /// Or the status every point of the chunk would report.
    [[nodiscard]] static std::variant<plant_ground, plant_status> prepare(const fp::FpScope& scope,
                                                                          const plant_chunk_view& chunk) noexcept;

    /// MapPreparedFoliageSupport.Sample for a point of the chunk. Views in the answer end with this object.
    [[nodiscard]] plant_surface_point sample(const fp::FpScope& scope, float x, float z,
                                             plant_worker& worker) const noexcept;
    [[nodiscard]] bool indoor(std::string_view space) const { return space_->indoor(space); }

  private:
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
        /// Empty without world paint, when the paint of the shape holds.
        std::vector<paint_coverage> paint;
    };
    struct grid {
        const effective_surface* surface;
        float cell_size;
        lattice_rect cells;
        std::vector<std::int32_t> index;
        std::vector<cell> rows;
        std::vector<patch> patches;
    };
    struct builder;

    explicit plant_ground(const plant_chunk_view& chunk) noexcept : chunk_(&chunk) {}
    [[nodiscard]] plant_surface_point decide(const fp::FpScope& scope, float x, float z, float density,
                                             plant_worker& worker) const;

    const plant_chunk_view* chunk_;
    std::vector<grid> grids_;
    /// Set in every prepared chunk.
    std::optional<plant_space> space_;
};

} // namespace khaoz::worlddata::map
