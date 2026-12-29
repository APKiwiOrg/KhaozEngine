#pragma once

#include "water_polygon.hpp"
#include "water_work.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

class water_domain_piece;

/// Borrowed part bounds or authored pieces and their exact limbs outlive the index.
class water_bounds_index {
  public:
    explicit water_bounds_index(std::span<const water_geometry::bounds> bounds,
                                scene_acquisition_admission::workspace* work = nullptr);
    explicit water_bounds_index(std::span<const water_domain_piece> pieces,
                                scene_acquisition_admission::workspace* work = nullptr);
    [[nodiscard]] std::vector<std::uint32_t> overlapping(const water_geometry::bounds& query,
                                                         water_pair_budget* budget = nullptr,
                                                         scene_acquisition_admission::workspace* work = nullptr) const;

  private:
    struct node {
        std::array<std::size_t, 4> extremes;
        std::size_t begin;
        std::size_t end;
        std::size_t left;
        std::size_t right;
    };

    using sources = std::variant<std::span<const water_geometry::bounds>, std::span<const water_domain_piece>>;
    void build_table(scene_acquisition_admission::workspace* work);
    [[nodiscard]] water_geometry::bounds box(std::size_t rank) const;
    [[nodiscard]] water_geometry::bounds extent(const node& value) const;
    class build;
    sources source_;
    std::vector<std::size_t> order_;
    std::vector<node> nodes_;
};

} // namespace khaoz::worlddata::map
