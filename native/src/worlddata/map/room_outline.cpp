#include "room_outline.hpp"

#include "answer_errors.hpp"
#include "lattice_answer.hpp"
#include "membership_prism_piece.hpp"
#include "resource_pose.hpp"
#include "surface_ranges.hpp"
#include "water_exact.hpp"
#include "water_polygon.hpp"

#include <cstddef>
#include <memory_resource>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

/// No area lies in a window without a width, so it looks a step to each side.
void open_up(exact_value& low, exact_value& high) {
    if (low != high)
        return;
    const auto middle = low;
    exact_value step;
    require(exact_value::make(1, pose_quantum, step));
    require(middle.subtract(step, low));
    require(middle.add(step, high));
}

} // namespace

bool outline_meets(const fp::FpScope& scope, const water_domain& outline, const resource_pose* pose,
                   const membership_rect& window) {
    auto open = window;
    open_up(open.minimum.x, open.maximum.x);
    open_up(open.minimum.z, open.maximum.z);
    const water_geometry::bounds box{wide_xz::from(open.minimum), wide_xz::from(open.maximum)};
    water_exact_storage storage(*std::pmr::new_delete_resource());
    std::vector<wide_xz> ring;
    for (std::size_t at = 0; at < outline.rects.size() + outline.rings.size(); ++at) {
        const membership_prism_piece piece{outline, at};
        ring.clear();
        ring.reserve(piece.size());
        for (std::size_t vertex = 0; vertex < piece.size(); ++vertex) {
            exact_xz point{};
            require(frame_world(ground_frame{outline.frame, 0}, piece.address(vertex), point));
            ring.push_back(wide_xz::from(pose != nullptr ? lattice_value(pose->xz(scope, point)) : point));
        }
        if (!water_geometry::clip_to_rect(storage, ring, box).empty())
            return true;
    }
    return false;
}

} // namespace khaoz::worlddata::map
