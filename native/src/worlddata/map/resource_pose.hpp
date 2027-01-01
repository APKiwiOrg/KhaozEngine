#pragma once

#include "exact_value.hpp"
#include "ground_shape.hpp"
#include "resource_transforms.hpp"

#include <cstdint>
#include <optional>
#include <string_view>
#include <utility>

namespace khaoz::worlddata::map {

inline constexpr std::int64_t pose_quantum = 1'048'576;
inline constexpr double pose_world_limit = 1'000'000;

[[nodiscard]] std::pair<double, double> yaw_sin_cos(const fp::FpScope& scope, double radians) noexcept;
[[nodiscard]] lattice_result<effective_transform> valid_pose(const fp::FpScope& scope,
                                                             effective_transform pose) noexcept;
[[nodiscard]] lattice_result<effective_transform>
compose_pose(const fp::FpScope& scope, const effective_transform& parent, const effective_transform& local) noexcept;

struct posed_point {
    double x;
    double y;
    double z;
};
/// Where a pose takes a point of its own, as compose_pose does it. Without a pose the point stays.
[[nodiscard]] lattice_result<posed_point>
place_point(const fp::FpScope& scope, const std::optional<effective_transform>& pose, posed_point point) noexcept;
[[nodiscard]] lattice_result<exact_value> freeze_coordinate(const fp::FpScope& scope, double value) noexcept;
[[nodiscard]] std::optional<refusal> require_within_world(const fp::FpScope& scope, std::string_view owner, double x,
                                                          double y, double z) noexcept;

class resource_pose {
  public:
    explicit resource_pose(effective_transform pose) noexcept : pose_(pose) {}

    [[nodiscard]] const effective_transform& transform() const noexcept { return pose_; }
    [[nodiscard]] lattice_result<exact_xz> xz(const fp::FpScope& scope, exact_xz local) const noexcept;
    [[nodiscard]] lattice_result<exact_point> point(const fp::FpScope& scope, exact_point local) const noexcept;
    [[nodiscard]] lattice_result<exact_value> height(const fp::FpScope& scope, exact_value local) const noexcept;
    [[nodiscard]] lattice_result<float3> normal(const fp::FpScope& scope, float3 local) const noexcept;

  private:
    effective_transform pose_;
};

} // namespace khaoz::worlddata::map
