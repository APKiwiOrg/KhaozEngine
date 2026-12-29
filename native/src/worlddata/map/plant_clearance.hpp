#pragma once

#include "plant_clearance_work.hpp"
#include "plant_door_index.hpp"
#include "plant_ground.hpp"

#include <array>
#include <atomic>
#include <cstddef>
#include <memory>
#include <optional>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct plant_clearance_options {
    bool cache_answers = true;
    std::atomic_size_t* target_questions = nullptr;
    std::atomic_size_t* door_candidates = nullptr;
    std::atomic_size_t* mask_candidates = nullptr;
};

/// MapPreparedFoliageClearance: the blockers, doors, roofs and masks of one chunk, and the fade at the edge. It borrows
/// the ground it was prepared over.
class plant_clearance {
  public:
    /// Or the status every point of the chunk would report.
    [[nodiscard]] static std::variant<plant_clearance, plant_failure> prepare(const fp::FpScope& scope,
                                                                              const plant_ground& ground,
                                                                              plant_clearance_options options = {},
                                                                              plant_work* work = nullptr) noexcept;

    /// MapPreparedFoliageClearance.Evaluate of a sampled point of the chunk.
    [[nodiscard]] plant_surface_point evaluate(const fp::FpScope& scope, const plant_surface_point& point, float x,
                                               float z, plant_worker& worker,
                                               plant_clearance_work* work = nullptr) const noexcept;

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
    struct door_target;
    using tile = std::variant<plant_reason, plant_status>;

    class cell_answer {
      public:
        [[nodiscard]] std::optional<tile> read(std::optional<std::string_view> space) noexcept;
        void publish(std::optional<std::string_view> space, tile value) noexcept;

      private:
        std::atomic_flag busy_{};
        bool present_ = false;
        std::optional<std::string_view> space_;
        tile value_{};
    };

    struct grid_clearance {
        std::optional<std::int32_t> ordinal;
        std::size_t first_cell = 0;
    };
    static_assert(sizeof(cell_answer) + sizeof(std::size_t) <= 48);

    explicit plant_clearance(const plant_ground& ground, plant_clearance_options options) noexcept
        : chunk_(ground.chunk_), ground_(&ground), options_(options) {}
    void prepare_cell_answers();
    void prepare_doors();
    [[nodiscard]] static plant_door_bounds door_bounds(const entry& door) noexcept;
    [[nodiscard]] tile door_reason(const fp::FpScope& scope, const plant_surface_point& point, float x, float z,
                                   std::optional<std::int32_t> ordinal, plant_worker& worker,
                                   plant_clearance_work& work) const;
    [[nodiscard]] tile own_tile_reason(const fp::FpScope& scope, const plant_surface_point& point, float x, float z,
                                       std::optional<std::int32_t>& ordinal, plant_clearance_work& work) const;
    [[nodiscard]] tile tile_reason(const fp::FpScope& scope, const plant_surface_point& point, float x, float z,
                                   plant_clearance_work& work,
                                   std::optional<std::int32_t>* accepted_ordinal = nullptr) const;
    [[nodiscard]] std::variant<bool, plant_status> applies(const fp::FpScope& scope, const entry& of,
                                                           const plant_surface_point& point,
                                                           std::optional<std::int32_t> sample, float x, float z,
                                                           plant_clearance_work& work,
                                                           door_target* kept = nullptr) const;
    [[nodiscard]] std::variant<float, plant_status> edge(const fp::FpScope& scope, const plant_surface_point& point,
                                                         float x, float z, plant_worker& worker,
                                                         plant_clearance_work& work) const;

    const plant_chunk_view* chunk_;
    const plant_ground* ground_;
    plant_clearance_options options_;
    std::vector<entry> entries_;
    std::vector<entry> doors_;
    std::size_t target_door_search_cost_ = 0;
    std::optional<plant_door_index> door_index_;
    std::vector<grid_clearance> grids_;
    std::unique_ptr<cell_answer[]> own_answers_;
    /// One word for each index cell of each grid: the outcome of the cell and of its four neighbours without one.
    std::vector<std::unique_ptr<std::atomic<std::uint32_t>[]>> cardinals_;
};

} // namespace khaoz::worlddata::map
