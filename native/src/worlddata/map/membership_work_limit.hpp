#pragma once

#include "space_refusal.hpp"

#include <cstddef>
#include <cstdint>
#include <string_view>

namespace khaoz::worlddata::map {

inline constexpr std::size_t max_membership_parts = 4096;
inline constexpr std::string_view membership_parts_budget = "MaxMembershipParts";

struct membership_count_refusal {
    std::string_view budget;
    std::size_t actual;
    std::size_t limit;

    [[nodiscard]] space_refusal finding() const noexcept {
        space_refusal result{refusal_reason::work_capacity_exceeded};
        result.detail.budget(budget).actual_count(static_cast<std::int64_t>(actual)).limit(static_cast<std::int64_t>(limit));
        return result;
    }
};

inline void check_membership_part(std::size_t existing) {
    if (existing >= max_membership_parts)
        throw membership_count_refusal{membership_parts_budget, existing + 1, max_membership_parts};
}

} // namespace khaoz::worlddata::map
