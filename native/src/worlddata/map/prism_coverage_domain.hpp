#pragma once

#include "membership_coordinates.hpp"
#include "prism_coverage_geometry.hpp"
#include "prism_coverage_workspace.hpp"

namespace khaoz::worlddata::map::prism_coverage {

class pair_budget {
  public:
    explicit pair_budget(std::int32_t limit) noexcept : limit_(limit) {}
    void charge(std::int64_t count = 1);

  private:
    std::int64_t limit_;
    std::int64_t charged_ = 0;
};

struct room_domain {
    const topology_record* record;
    const prism_domain* prism;
    std::size_t owner;
    std::size_t parent;
    std::size_t witness_rank;
    std::vector<polygon> rings;
    std::vector<bounds> extents;
    std::size_t largest = 0;
    membership_rect extent{};
};

struct convex_piece {
    polygon points;
    bounds extent;
};

[[nodiscard]] std::size_t domain_bytes(const prism_domain& prism);
[[nodiscard]] std::size_t convex_bytes(arithmetic& math, const room_domain& room);
void compile_domain(const fp::FpScope& fp, const map_effective_view& view, room_domain& room, arithmetic& math,
                    std::pmr::memory_resource& storage);
[[nodiscard]] std::vector<convex_piece> convex_parts(arithmetic& math, polygon_view ring, pair_budget& work,
                                                     std::pmr::memory_resource& storage);
[[nodiscard]] vertical_bounds room_heights(const fp::FpScope& fp, const map_effective_view& view,
                                           const room_domain& room);

} // namespace khaoz::worlddata::map::prism_coverage
