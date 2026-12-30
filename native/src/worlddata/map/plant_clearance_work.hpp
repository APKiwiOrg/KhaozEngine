#pragma once

#include "refusal.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <exception>
#include <optional>

namespace khaoz::worlddata::map {

struct plant_clearance_exhausted final : std::exception {};

class plant_clearance_work {
  public:
    static constexpr std::size_t max_work = 1'048'576;
    static constexpr std::size_t target_cost = 32;

    [[nodiscard]] static constexpr std::size_t search_cost(std::size_t rows) noexcept { return 1 + rows / 64; }

    explicit plant_clearance_work(std::size_t limit = max_work) noexcept : limit_(std::min(limit, max_work)) {}

    void take(std::size_t units) {
        if (units > limit_ - used_) {
            exhausted_ = true;
            throw plant_clearance_exhausted{};
        }
        used_ += units;
    }

    [[nodiscard]] std::size_t used() const noexcept { return used_; }

    [[nodiscard]] std::optional<refusal> capacity() const noexcept {
        if (!exhausted_)
            return std::nullopt;
        return refusal(refusal_reason::work_capacity_exceeded)
            .budget("MaxFoliageClearanceWork")
            .actual_count(static_cast<std::int64_t>(limit_) + 1)
            .limit(static_cast<std::int64_t>(limit_));
    }

  private:
    std::size_t limit_;
    std::size_t used_ = 0;
    bool exhausted_ = false;
};

} // namespace khaoz::worlddata::map
