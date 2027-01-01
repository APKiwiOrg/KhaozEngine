#include "floor_places.hpp"

#include "answer_errors.hpp"
#include "map_text.hpp"
#include "resource_pose.hpp"
#include "scene_capture_checks.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {
namespace {

bool stand_alike(const effective_transform& a, const effective_transform& b) noexcept {
    return a.x == b.x && a.z == b.z && a.yaw_radians == b.yaw_radians && a.scale == b.scale;
}

} // namespace

floor_places::floor_places(std::vector<moved_floor> moved) : floor_places() {
    std::ranges::sort(moved, ordinal_less{}, &moved_floor::surface);
    moved_.reserve(moved.size());
    for (const auto& floor : moved) {
        const auto same = [&](const effective_transform& pose) { return stand_alike(pose, floor.pose); };
        const auto at = std::ranges::find_if(poses_, same);
        moved_.push_back({floor.surface, static_cast<std::uint32_t>(at - poses_.begin())});
        if (at == poses_.end())
            poses_.push_back(floor.pose);
    }
}

std::uint32_t floor_places::of(std::string_view surface) const noexcept {
    const auto at = std::ranges::lower_bound(moved_, surface, ordinal_less{}, &standing_floor::surface);
    return at != moved_.end() && at->surface == surface ? at->place : 0;
}

exact_xz floor_places::point(const exact_xz& at, way through) const {
    const fp::FpScope fp;
    const auto world = scene_value(resource_pose(poses_[through.from]).xz(fp, at));
    const auto& pose = poses_[through.to];
    const auto [sine, cosine] = yaw_sin_cos(fp, pose.yaw_radians);
    const auto x = world.x.to_double(fp) - pose.x, z = world.z.to_double(fp) - pose.z;
    return {scene_value(freeze_coordinate(fp, (cosine * x - sine * z) / pose.scale)),
            scene_value(freeze_coordinate(fp, (sine * x + cosine * z) / pose.scale))};
}

exact_value floor_places::margin(std::uint32_t place) const {
    // Both the point in the world and the one that comes out are rounded to this step.
    constexpr double step = 1.0 / pose_quantum;
    const fp::FpScope fp;
    return scene_value(freeze_coordinate(fp, 2 * step / poses_[place].scale + 2 * step));
}

exact_value floor_places::length(const exact_value& stretch, way through) const {
    constexpr double step = 1.0 / pose_quantum;
    const fp::FpScope fp;
    return scene_value(
        freeze_coordinate(fp, stretch.to_double(fp) * poses_[through.from].scale / poses_[through.to].scale + step));
}

} // namespace khaoz::worlddata::map
