#pragma once

#include "int128.hpp"
#include "refusal.hpp"
#include "scene_acquisition_admission.hpp"
#include "space_effective_view.hpp"

#include <cstdint>
#include <exception>
#include <optional>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::map {

struct water_domain;
struct membership_context_preparation;

[[nodiscard]] membership_context_preparation
scene_bound_preparation(scene_acquisition_admission::workspace* scene) noexcept;

struct water_work_limits {
    std::int32_t pieces = 65'536;
    std::int32_t piece_vertices = 262'144;
    std::int32_t footprint_cells = 4'194'304;
    std::int32_t bound_faces = 1'048'576;
    std::int32_t pair_checks = 16'777'216;
    std::int32_t triangles = 1'048'576;
    std::int32_t bound_cells = 4'194'304;
    space_refinement_limits reads{};
};

/// The first negative caller allowance in validation order.
[[nodiscard]] std::string_view invalid_water_work_limit(const water_work_limits& limits) noexcept;

struct water_work {
    std::int32_t pieces = 0;
    std::int32_t piece_vertices = 0;
    std::int32_t footprint_rects = 0;
    std::int32_t footprint_cells = 0;
    std::int32_t bound_reads = 0;
    std::int32_t upper_faces = 0;
    std::int32_t lower_faces = 0;
    std::int32_t pair_checks = 0;
    std::int32_t triangles = 0;
    std::int32_t bound_slots = 0;
    std::int32_t bound_cells = 0;
};

struct water_work_refusal final : std::exception {
    water_work_refusal(refusal reason, std::optional<uint128> requested) noexcept
        : finding(std::move(reason)), capacity_requested(requested) {}

    refusal finding;
    std::optional<uint128> capacity_requested;
};

enum class water_budget_mode : std::uint8_t { compile, validation };

class water_pair_budget {
  public:
    explicit water_pair_budget(std::int64_t limit = water_work_limits{}.pair_checks,
                               water_budget_mode mode = water_budget_mode::validation,
                               water_pair_budget* parent = nullptr);
    void charge(std::uint64_t checks);
    [[nodiscard]] std::uint64_t charged() const noexcept { return charged_; }

  private:
    std::uint64_t limit_;
    water_budget_mode mode_;
    water_pair_budget* parent_;
    std::uint64_t charged_ = 0;
};

struct water_bound_traversal {
    uint128 slots;
    uint128 cells;
};

class water_work_meter {
  public:
    explicit water_work_meter(const water_work_limits& limits, scene_acquisition_admission::workspace* scene = nullptr);
    void charge_domain(const water_domain& domain);
    void charge_footprint_cells(std::int32_t cells);
    void count_footprint_rects(std::int32_t rects);
    void charge_bound_traversal(water_bound_traversal traversal);
    void charge_read(std::int64_t faces, scene_acquisition_admission::workspace* chunk = nullptr);
    [[nodiscard]] scene_acquisition_admission::workspace* scene() const noexcept { return scene_; }
    void count_upper_faces(std::int32_t faces);
    void count_lower_faces(std::int32_t faces);
    void charge_triangles(std::int32_t triangles);
    [[nodiscard]] water_pair_budget& pairs() noexcept { return pairs_; }
    [[nodiscard]] water_work work() const noexcept;

  private:
    water_work_limits limits_;
    scene_acquisition_admission::workspace* scene_;
    water_pair_budget pairs_;
    water_work counts_;
    std::int64_t bound_faces_ = 0;
    water_bound_traversal traversal_{};
};

} // namespace khaoz::worlddata::map
