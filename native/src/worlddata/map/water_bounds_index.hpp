#pragma once

#include "water_polygon.hpp"
#include "water_work.hpp"

#include <cstddef>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

/// The part bounds and their exact limbs outlive the index.
class water_bounds_index {
  public:
    explicit water_bounds_index(std::span<const water_geometry::bounds> bounds);
    [[nodiscard]] std::vector<std::size_t> overlapping(const water_geometry::bounds& query,
                                                       water_pair_budget* budget = nullptr) const;

    [[nodiscard]] std::vector<std::size_t> containing(const wide_xz& point) const;

  private:
    struct node {
        water_geometry::bounds extent;
        std::size_t begin;
        std::size_t end;
        std::size_t left;
        std::size_t right;
    };

    template <typename Match>
    [[nodiscard]] std::vector<std::size_t> collect(Match match, water_pair_budget* budget) const;

    class build;
    std::span<const water_geometry::bounds> bounds_;
    std::vector<std::size_t> order_;
    std::vector<node> nodes_;
};

} // namespace khaoz::worlddata::map
