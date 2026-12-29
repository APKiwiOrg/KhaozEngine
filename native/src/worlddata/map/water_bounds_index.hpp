#pragma once

#include "water_polygon.hpp"
#include "water_work.hpp"

#include <array>
#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

/// The part bounds and their exact limbs outlive the index.
class water_bounds_index {
  public:
    explicit water_bounds_index(std::span<const water_geometry::bounds> bounds,
                                scene_acquisition_admission::workspace* work = nullptr);
    [[nodiscard]] std::vector<std::size_t> overlapping(const water_geometry::bounds& query,
                                                       water_pair_budget* budget = nullptr) const;

  private:
    struct node {
        std::array<std::size_t, 4> extremes;
        std::size_t begin;
        std::size_t end;
        std::size_t left;
        std::size_t right;
    };

    [[nodiscard]] water_geometry::bounds extent(const node& value) const noexcept;
    class build;
    std::span<const water_geometry::bounds> bounds_;
    std::vector<std::size_t> order_;
    std::vector<node> nodes_;
};

} // namespace khaoz::worlddata::map
