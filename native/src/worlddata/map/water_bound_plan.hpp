#pragma once

#include "membership_bound_context.hpp"
#include "water_bound_source.hpp"

#include <optional>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct water_bound_plan {
    std::vector<membership_bound_request> cells;
    std::vector<space_legacy_tag> compatibility;
};

using water_plan_result = std::variant<water_bound_plan, water_bound_gap>;

class water_bound_planner {
  public:
    water_bound_planner(const map_effective_view& view, const space_refinement_limits& limits,
                        water_work_meter* meter = nullptr);
    water_bound_planner(const membership_bound_context& prepared, const space_refinement_limits& limits,
                        water_work_meter& meter);
    [[nodiscard]] water_plan_result plan(const fp::FpScope& scope, const water_bound_request& input);
    [[nodiscard]] const membership_patch_validation& validation() const noexcept { return validation_; }
    [[nodiscard]] membership_patch_validation take_validation() && noexcept { return std::move(validation_); }

  private:
    [[nodiscard]] water_plan_result physical(const fp::FpScope& scope, const water_bound_request& input, bool lower);
    [[nodiscard]] water_plan_result opening(const fp::FpScope& scope, const water_bound_request& input, bool lower);
    void charge_faces(std::int64_t faces, bool lower);
    [[nodiscard]] std::variant<std::size_t, membership_cold_failure> validated_patch(patch_key_view key);

    const map_effective_view& view_;
    space_refinement_limits limits_;
    water_work_meter* meter_;
    membership_patch_validation validation_;
    const membership_bound_context* prepared_ = nullptr;
};

[[nodiscard]] bound_source_result read_water_bound_plan(const membership_bound_context& context,
                                                        const water_bound_plan& plan);

} // namespace khaoz::worlddata::map
