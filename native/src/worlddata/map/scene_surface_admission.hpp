#pragma once

#include "map_text.hpp"
#include "refusal_error.hpp"
#include "scene_acquisition_admission.hpp"
#include "surface_payload_stamps.hpp"
#include "surface_scope.hpp"

#include <cstdint>
#include <optional>
#include <set>
#include <string_view>

namespace khaoz::worlddata::map {

/// Shares the scene's allowances across native closure, support, paint and published views.
class scene_surface_admission {
  public:
    scene_surface_admission(std::int32_t& scopes, std::int32_t scope_limit,
                            std::optional<std::int32_t> paint_target_limit,
                            scene_acquisition_admission* shared = nullptr)
        : scopes_(scopes), scope_limit_(scope_limit), paint_target_limit_(paint_target_limit), shared_(shared) {}

    [[nodiscard]] scene_acquisition_admission* shared() const noexcept { return shared_; }
    [[nodiscard]] bool counts_work() const noexcept { return counts_work_; }
    [[nodiscard]] surface_payload_observer payloads() const noexcept { return payloads_; }
    void observe_payloads(surface_payload_observer observer) noexcept { payloads_ = observer; }
    void count_resolution_work(bool requested) noexcept { counts_work_ = requested; }

    void before_scope(const space_scope& scope) {
        if (const auto error = check_scope(scope))
            reject(*error);
        if (!counts_work_)
            return;
        if (scopes_ >= scope_limit_)
            at_capacity("MaxPatchScopes", static_cast<std::int64_t>(scopes_) + 1, scope_limit_);
        if (shared_)
            shared_->before_scope();
        ++scopes_;
    }

    void before_paint_target(std::string_view id) {
        if (paint_target_limit_ && paint_targets_.insert(id).second &&
            paint_targets_.size() > static_cast<std::size_t>(*paint_target_limit_))
            at_capacity("MaxPaintTargets", static_cast<std::int64_t>(paint_targets_.size()), *paint_target_limit_);
    }

  private:
    [[noreturn]] static void at_capacity(std::string_view budget, std::int64_t count, std::int64_t limit) {
        reject(refusal(refusal_reason::work_capacity_exceeded).budget(budget).actual_count(count).limit(limit));
    }

    std::int32_t& scopes_;
    std::int32_t scope_limit_;
    std::optional<std::int32_t> paint_target_limit_;
    scene_acquisition_admission* shared_;
    bool counts_work_ = true;
    surface_payload_observer payloads_;
    std::set<std::string_view, ordinal_less> paint_targets_;
};

} // namespace khaoz::worlddata::map
