#pragma once

#include "map_text.hpp"
#include "refusal_error.hpp"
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
                            std::optional<std::int32_t> paint_target_limit)
        : scopes_(scopes), scope_limit_(scope_limit), paint_target_limit_(paint_target_limit) {}

    void before_scope(const space_scope& scope) {
        if (const auto error = check_scope(scope))
            reject(*error);
        if (scopes_ >= scope_limit_)
            at_capacity("MaxPatchScopes", static_cast<std::int64_t>(scopes_) + 1, scope_limit_);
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
    std::set<std::string_view, ordinal_less> paint_targets_;
};

} // namespace khaoz::worlddata::map
