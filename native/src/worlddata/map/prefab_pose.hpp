#pragma once

#include "prefab_records.hpp"

namespace khaoz::worlddata::map {

[[nodiscard]] inline bool same_prefab_pose(const effective_transform& left, const effective_transform& right) noexcept {
    return left.x == right.x && left.y == right.y && left.z == right.z && left.yaw_radians == right.yaw_radians &&
           left.scale == right.scale;
}

[[nodiscard]] inline effective_transform prefab_pose_components(const prefab_transform& pose) noexcept {
    return {pose.position.x, pose.position.y, pose.position.z, pose.yaw_radians, pose.scale};
}

[[nodiscard]] inline bool same_prefab_pose(const prefab_transform& left, const prefab_transform& right) noexcept {
    return same_prefab_pose(prefab_pose_components(left), prefab_pose_components(right));
}

} // namespace khaoz::worlddata::map
