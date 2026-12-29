#pragma once

#include "refusal_error.hpp"

#include <cstddef>
#include <cstdint>
#include <string_view>

namespace khaoz::worlddata::map::prism_coverage {

inline constexpr std::string_view fragment_budget = "MaxPrismFragmentWork";
inline constexpr std::size_t fragment_limit = 1'048'576;
inline constexpr std::string_view occupied_clip_budget = "MaxOccupiedClipWork";
inline constexpr std::size_t occupied_clip_limit = 262'144;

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

class occupied_clip_work {
  public:
    explicit occupied_clip_work(std::size_t& accepted) noexcept : accepted_(accepted) {}

    [[nodiscard]] static bool tracks(std::size_t corners) noexcept {
        constexpr std::size_t small_polygon_corners = 8;
        return corners > small_polygon_corners;
    }

    void half_plane(std::size_t vertices) {
        charge_work(accepted_, vertices + 1, {occupied_clip_budget, occupied_clip_limit});
    }

  private:
    std::size_t& accepted_;
};

[[nodiscard]] inline bool is_strict_work_limit(const refusal& detail) noexcept {
    return detail.reason == refusal_reason::work_capacity_exceeded &&
           (detail.budget().view() == fragment_budget || detail.budget().view() == occupied_clip_budget);
}

} // namespace khaoz::worlddata::map::prism_coverage
