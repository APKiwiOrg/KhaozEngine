#pragma once

#include "plant_ground.hpp"

#include <array>
#include <atomic>
#include <cstddef>
#include <memory>
#include <optional>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

/// MapPreparedFoliageClearance: the blockers, doors, roofs and masks of one chunk, and the fade at the edge. It borrows
/// the ground it was prepared over.
class plant_clearance {
  public:
    /// Or the status every point of the chunk would report.
    [[nodiscard]] static std::variant<plant_clearance, plant_failure> prepare(const fp::FpScope& scope,
                                                                              const plant_ground& ground) noexcept;

    /// MapPreparedFoliageClearance.Evaluate of a sampled point of the chunk.
    [[nodiscard]] plant_surface_point evaluate(const fp::FpScope& scope, const plant_surface_point& point, float x,
                                               float z, plant_worker& worker) const noexcept;

  private:
    struct entry {
        std::string_view seated;
        foliage::clearance_kind kind;
        const foliage::binding* target;
        std::array<exact_xz, 4> corners;
        float centre_x;
        float centre_z;
        float door_radius;
        double min_x;
        double min_z;
        double max_x;
        double max_z;
        /// The level of the managed spatial index, which orders what a point query returns.
        std::int32_t level;
        std::size_t rank;
        std::optional<std::int32_t> ordinal{};
    };
    struct builder;
    using tile = std::variant<plant_reason, plant_status>;

    explicit plant_clearance(const plant_ground& ground) noexcept : chunk_(ground.chunk_), ground_(&ground) {}
    [[nodiscard]] tile tile_reason(const fp::FpScope& scope, const plant_surface_point& point, float x, float z,
                                   std::optional<std::int32_t>* accepted_ordinal = nullptr) const;
    [[nodiscard]] std::variant<bool, plant_status> applies(const fp::FpScope& scope, const entry& of,
                                                           const plant_surface_point& point,
                                                           std::optional<std::int32_t> sample, float x, float z) const;
    [[nodiscard]] std::variant<float, plant_status> edge(const fp::FpScope& scope, const plant_surface_point& point,
                                                         float x, float z, plant_worker& worker) const;

    const plant_chunk_view* chunk_;
    const plant_ground* ground_;
    std::vector<entry> entries_;
    std::vector<std::optional<std::int32_t>> grid_ordinals_;
    /// One word for each index cell of each grid: the outcome of the cell and of its four neighbours without one.
    std::vector<std::unique_ptr<std::atomic<std::uint32_t>[]>> cardinals_;
};

} // namespace khaoz::worlddata::map
