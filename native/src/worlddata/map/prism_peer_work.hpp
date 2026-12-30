#pragma once

#include "prism_coverage_work.hpp"

namespace khaoz::worlddata::map::prism_coverage {

inline constexpr std::string_view peer_budget = "MaxPrismPeerChecks";
inline constexpr std::size_t peer_limit = 262'144;

[[nodiscard]] inline bool is_validation_work_limit(const refusal& detail) noexcept {
    return is_strict_work_limit(detail) ||
           (detail.reason == refusal_reason::work_capacity_exceeded && detail.budget().view() == peer_budget);
}

} // namespace khaoz::worlddata::map::prism_coverage
