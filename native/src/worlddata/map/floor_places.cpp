#include "floor_places.hpp"

#include "answer_errors.hpp"
#include "map_text.hpp"
#include "resource_pose.hpp"
#include "scene_capture_checks.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <functional>
#include <tuple>

namespace khaoz::worlddata::map {
namespace {

template <typename T> void make_room(std::vector<T>& list, std::size_t more) {
    if (list.capacity() - list.size() < more)
        list.reserve(std::max(list.size() + more, 2 * list.capacity()));
}

/// Everything by which two floors can stand in different places.
auto stand_of(const effective_transform& pose) noexcept {
    return std::tuple(pose.x, pose.z, pose.yaw_radians, pose.scale);
}

} // namespace

floor_places::floor_places(std::vector<moved_floor> moved) : floor_places() {
    std::ranges::sort(moved, ordinal_less{}, &moved_floor::surface);
    reserve(moved.size());
    for (const auto& floor : moved)
        add(floor);
}

void floor_places::reserve(std::size_t more) {
    make_room(poses_, more);
    make_room(ordered_, more);
    make_room(moved_, more);
}

void floor_places::add(const moved_floor& floor) {
    const auto stand = [&](std::uint32_t place) { return stand_of(poses_[place]); };
    const auto at = std::ranges::lower_bound(ordered_, stand_of(floor.pose), std::less{}, stand);
    auto place = static_cast<std::uint32_t>(poses_.size());
    if (at != ordered_.end() && stand(*at) == stand_of(floor.pose)) {
        place = *at;
    } else {
        // The lists point into the poses, so the pose comes first.
        poses_.push_back(floor.pose);
        ordered_.insert(at, place);
    }
    moved_.insert(std::ranges::upper_bound(moved_, floor.surface, ordinal_less{}, &standing_floor::surface),
                  {floor.surface, place});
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
