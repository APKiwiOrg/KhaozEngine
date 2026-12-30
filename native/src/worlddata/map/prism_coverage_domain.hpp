#pragma once

#include "membership_coordinates.hpp"
#include "prism_coverage_geometry.hpp"
#include "prism_coverage_workspace.hpp"

#include <array>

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
    bool world_rings = false;
};

struct convex_piece {
    using triangle = std::array<wide_xz, 3>;

    std::variant<polygon_view, triangle> geometry;
    bounds extent;
    bool rectangle = false;

    [[nodiscard]] polygon_view points() const noexcept {
        if (const auto* ring = std::get_if<polygon_view>(&geometry))
            return *ring;
        return *std::get_if<triangle>(&geometry);
    }
};

[[nodiscard]] std::size_t domain_bytes(const prism_domain& prism);
void compile_domain(const fp::FpScope& fp, const map_effective_view& view, room_domain& room, arithmetic& math,
                    std::pmr::memory_resource& storage);
[[nodiscard]] std::vector<convex_piece> convex_parts(arithmetic& math, polygon_view ring, pair_budget& work,
                                                     workspace::charge& bytes, const room_domain& room,
                                                     std::size_t piece);
[[nodiscard]] vertical_bounds room_heights(const fp::FpScope& fp, const map_effective_view& view,
                                           const room_domain& room);

} // namespace khaoz::worlddata::map::prism_coverage
