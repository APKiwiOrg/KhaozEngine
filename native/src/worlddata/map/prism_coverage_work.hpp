#pragma once

#include "refusal_error.hpp"

#include <cstddef>
#include <cstdint>
#include <string_view>

namespace khaoz::worlddata::map::prism_coverage {

inline constexpr std::string_view fragment_budget = "MaxPrismFragmentWork";
inline constexpr std::size_t fragment_limit = 1'048'576;

struct work_ceiling {
    std::string_view budget;
    std::size_t limit;
};

inline void charge_work(std::size_t& accepted, std::size_t increment, work_ceiling ceiling) {
    const auto requested = accepted + increment;
    if (requested > ceiling.limit)
        reject(refusal(refusal_reason::work_capacity_exceeded)
                   .budget(ceiling.budget)
                   .actual_count(static_cast<std::int64_t>(requested))
                   .limit(static_cast<std::int64_t>(ceiling.limit)));
    accepted = requested;
}

[[nodiscard]] inline bool is_strict_work_limit(const refusal& detail) noexcept {
    return detail.reason == refusal_reason::work_capacity_exceeded && detail.budget().view() == fragment_budget;
}

} // namespace khaoz::worlddata::map::prism_coverage
