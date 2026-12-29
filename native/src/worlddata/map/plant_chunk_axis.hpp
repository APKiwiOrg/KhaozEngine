#pragma once

#include "answer_errors.hpp"
#include "foliage.hpp"

#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {

enum class plant_axis : std::uint8_t { x, z };

class plant_chunk_axis {
  public:
    plant_chunk_axis(const foliage::layer& layer, plant_axis axis) noexcept
        : origin_(axis == plant_axis::x ? layer.origin_x : layer.origin_z),
          cell_size_(layer.cell_size) {}

    [[nodiscard]] float edge(std::int64_t index) const noexcept {
        return static_cast<float>(static_cast<double>(origin_) + static_cast<double>(index) * metres());
    }

    [[nodiscard]] float coordinate(float point) const noexcept { return (point - origin_) / cell_size_; }

    [[nodiscard]] std::int32_t owner(float point) const {
        constexpr auto first = std::numeric_limits<std::int32_t>::min();
        constexpr auto last = std::numeric_limits<std::int32_t>::max();
        const auto approximate = std::floor((static_cast<double>(point) - origin_) / metres());
        if (approximate >= first && approximate <= last) {
            const auto candidate = static_cast<std::int64_t>(approximate);
            if (edge(candidate) <= point && point < edge(candidate + 1))
                return static_cast<std::int32_t>(candidate);
        }
        auto low = static_cast<std::int64_t>(first);
        auto high = static_cast<std::int64_t>(last) + 1;
        while (low < high) {
            const auto middle = low + (high - low) / 2;
            if (edge(middle) > point)
                high = middle;
            else
                low = middle + 1;
        }
        const auto candidate = low - 1;
        if (candidate < first || !(point < edge(candidate + 1)))
            throw not_exact(exact_status::overflow);
        return static_cast<std::int32_t>(candidate);
    }

  private:
    [[nodiscard]] double metres() const noexcept { return 32.0 * static_cast<double>(cell_size_); }

    float origin_;
    float cell_size_;
};

} // namespace khaoz::worlddata::map
