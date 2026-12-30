#pragma once

#include "membership_coordinates.hpp"
#include "resource_pose.hpp"
#include "water_polygon.hpp"
#include "water_work.hpp"

#include <array>
#include <memory_resource>
#include <optional>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct water_convex_part {
    std::span<const wide_xz> ring;
    water_geometry::bounds extent;
};

class water_domain_piece {
  public:
    water_domain_piece(std::vector<exact_xz> ring, std::size_t index, bool rectangle);

    water_domain_piece(water_domain_piece&&) noexcept = default;
    water_domain_piece& operator=(water_domain_piece&&) noexcept = default;

    [[nodiscard]] std::span<const exact_xz> ring() const noexcept { return ring_; }
    [[nodiscard]] const membership_rect& extent() const noexcept { return extent_; }
    [[nodiscard]] bool contains(exact_xz point) const;
    [[nodiscard]] std::uint64_t inventory() const noexcept;
    [[nodiscard]] std::span<const water_convex_part> convex_parts(const fp::FpScope& scope, water_pair_budget& pairs);

  private:
    std::vector<exact_xz> ring_;
    std::vector<wide_xz> widened_;
    membership_rect extent_;
    std::size_t index_;
    bool rectangle_;
    std::vector<std::array<wide_xz, 3>> triangulated_;
    std::optional<std::vector<water_convex_part>> convex_;
};

struct water_domain_shape {
    std::vector<water_domain_piece> pieces;
    membership_rect extent;

    [[nodiscard]] bool contains(exact_xz point) const;
    [[nodiscard]] std::uint64_t inventory() const noexcept;
};

struct water_domain_failure {
    std::vector<refusal> findings;
};

using water_domain_result = std::variant<water_domain_shape, water_domain_failure>;

[[nodiscard]] water_domain_result compile_water_domain(const fp::FpScope& scope, const water_domain& domain,
                                                       const resource_pose* pose, water_pair_budget& pairs,
                                                       std::pmr::memory_resource& scratch);

struct water_domain_pair {
    water_domain_shape& first;
    water_domain_shape& second;
};

[[nodiscard]] bool water_domains_overlap(const fp::FpScope& scope, water_domain_pair domains, water_pair_budget& pairs,
                                         std::pmr::memory_resource& scratch);

} // namespace khaoz::worlddata::map
