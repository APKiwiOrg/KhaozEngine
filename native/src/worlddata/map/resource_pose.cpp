#include "resource_pose.hpp"

#include "worlddata/math/portable_math.hpp"

#include <array>
#include <cmath>

namespace khaoz::worlddata::map {
namespace {

std::optional<refusal> check_pose(const effective_transform& pose) noexcept {
    const std::array fields{std::pair{pose.x, "$.x"}, std::pair{pose.y, "$.y"}, std::pair{pose.z, "$.z"},
                            std::pair{pose.yaw_radians, "$.yawRadians"}, std::pair{pose.scale, "$.scale"}};
    for (const auto& [value, field] : fields) {
        if (!std::isfinite(value))
            return refusal(refusal_reason::value_nonfinite).field_path(field);
    }
    if (pose.scale <= 0)
        return refusal(refusal_reason::value_outside_range)
            .field_path("$.scale")
            .actual_number(pose.scale)
            .minimum_number(0);
    return std::nullopt;
}

double canonical_zero(double value) noexcept { return value == 0 ? 0.0 : value; }

} // namespace

std::pair<double, double> yaw_sin_cos(const fp::FpScope&, double radians) noexcept {
    return radians == 0 ? std::pair{radians, 1.0} : std::pair{math::sin(radians), math::cos(radians)};
}

lattice_result<effective_transform> valid_pose(const fp::FpScope&, effective_transform pose) noexcept {
    if (auto error = check_pose(pose))
        return std::move(*error);
    pose.x = canonical_zero(pose.x);
    pose.y = canonical_zero(pose.y);
    pose.z = canonical_zero(pose.z);
    pose.yaw_radians = canonical_zero(pose.yaw_radians);
    return pose;
}

lattice_result<effective_transform> compose_pose(const fp::FpScope& scope, const effective_transform& parent,
                                                 const effective_transform& local) noexcept {
    if (auto error = check_pose(parent))
        return std::move(*error);
    if (auto error = check_pose(local))
        return std::move(*error);
    const auto [s, c] = yaw_sin_cos(scope, parent.yaw_radians);
    const double x = local.x * parent.scale, z = local.z * parent.scale;
    return valid_pose(scope, {parent.x + c * x + s * z, parent.y + local.y * parent.scale, parent.z - s * x + c * z,
                              parent.yaw_radians + local.yaw_radians, parent.scale * local.scale});
}

lattice_result<posed_point> place_point(const fp::FpScope& scope, const std::optional<effective_transform>& pose,
                                        posed_point point) noexcept {
    if (!pose)
        return point;
    auto placed = compose_pose(scope, *pose, {point.x, point.y, point.z, 0, 1});
    if (auto* error = std::get_if<refusal>(&placed))
        return std::move(*error);
    if (const auto* status = std::get_if<exact_status>(&placed))
        return *status;
    const auto& stands = std::get<effective_transform>(placed);
    return posed_point{stands.x, stands.y, stands.z};
}

lattice_result<exact_value> freeze_coordinate(const fp::FpScope&, double value) noexcept {
    if (!std::isfinite(value))
        return refusal(refusal_reason::value_nonfinite).operation("Freeze").actual_number(value);
    if (std::abs(value) > pose_world_limit)
        return refusal(refusal_reason::value_outside_range)
            .operation("Freeze")
            .actual_number(value)
            .minimum_number(-pose_world_limit)
            .maximum_number(pose_world_limit);

    exact_value frozen;
    const auto rounded = static_cast<std::int64_t>(std::nearbyint(value * pose_quantum));
    if (const auto status = exact_value::make(rounded, pose_quantum, frozen); status != exact_status::ok)
        return status;
    return frozen;
}

std::optional<refusal> require_within_world(const fp::FpScope&, std::string_view owner, double x, double y,
                                            double z) noexcept {
    if (std::abs(x) > pose_world_limit || std::abs(y) > pose_world_limit || std::abs(z) > pose_world_limit)
        return refusal(refusal_reason::prefab_world_coordinate_limit_exceeded)
            .owner_id(owner)
            .position_x(x)
            .position_y(y)
            .position_z(z)
            .limit(static_cast<std::int64_t>(pose_world_limit));
    return std::nullopt;
}

lattice_result<exact_xz> resource_pose::xz(const fp::FpScope& scope, exact_xz local) const noexcept {
    if (auto error = check_pose(pose_))
        return std::move(*error);
    const auto [s, c] = yaw_sin_cos(scope, pose_.yaw_radians);
    const double x = local.x.to_double(scope) * pose_.scale, z = local.z.to_double(scope) * pose_.scale;
    auto world_x = freeze_coordinate(scope, pose_.x + c * x + s * z);
    if (auto* error = std::get_if<refusal>(&world_x))
        return std::move(*error);
    if (const auto* status = std::get_if<exact_status>(&world_x))
        return *status;
    auto world_z = freeze_coordinate(scope, pose_.z - s * x + c * z);
    if (auto* error = std::get_if<refusal>(&world_z))
        return std::move(*error);
    if (const auto* status = std::get_if<exact_status>(&world_z))
        return *status;
    return exact_xz{*std::get_if<exact_value>(&world_x), *std::get_if<exact_value>(&world_z)};
}

lattice_result<exact_point> resource_pose::point(const fp::FpScope& scope, exact_point local) const noexcept {
    auto horizontal = xz(scope, {local.x, local.z});
    if (auto* error = std::get_if<refusal>(&horizontal))
        return std::move(*error);
    if (const auto* status = std::get_if<exact_status>(&horizontal))
        return *status;
    auto vertical = height(scope, local.y);
    if (auto* error = std::get_if<refusal>(&vertical))
        return std::move(*error);
    if (const auto* status = std::get_if<exact_status>(&vertical))
        return *status;
    const auto [x, z] = *std::get_if<exact_xz>(&horizontal);
    return exact_point{x, *std::get_if<exact_value>(&vertical), z};
}

lattice_result<exact_value> resource_pose::height(const fp::FpScope& scope, exact_value local) const noexcept {
    if (auto error = check_pose(pose_))
        return std::move(*error);
    auto frozen = freeze_coordinate(scope, pose_.y + local.to_double(scope) * pose_.scale);
    if (auto* value = std::get_if<exact_value>(&frozen)) {
        exact_value result;
        if (const auto status = exact_value::from_single(value->to_single(), result); status != exact_status::ok)
            return status;
        return result;
    }
    return frozen;
}

lattice_result<float3> resource_pose::normal(const fp::FpScope& scope, float3 local) const noexcept {
    if (auto error = check_pose(pose_))
        return std::move(*error);
    const auto [s, c] = yaw_sin_cos(scope, pose_.yaw_radians);
    const auto x = static_cast<float>(c * local.x + s * local.z);
    const auto y = local.y;
    const auto z = static_cast<float>(-s * local.x + c * local.z);
    const float length = std::sqrt(x * x + y * y + z * z);
    return float3{x / length, y / length, z / length};
}

} // namespace khaoz::worlddata::map
