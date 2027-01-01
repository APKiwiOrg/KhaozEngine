#include "paint_window_search.hpp"

#include "answer_errors.hpp"
#include "composed_source.hpp"
#include "paint_regions.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <tuple>

namespace khaoz::worlddata::map {
namespace {

auto pose_terms(const space_pose& pose) noexcept {
    return std::tie(pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale);
}

} // namespace

surface_slot_rect paint_search_cells(const membership_rect& window, const paint_search_frame& paint,
                                     const paint_search_frame& target) {
    auto local = window;
    if (target.pose)
        require(local_search_rectangle(window, *target.pose, {}, local));
    surface_slot_rect halo;
    const fp::FpScope scope;
    const auto unit = target.frame.lattice.cell_unit_metres;
    exact_value cell;
    require(exact_value::make(unit.numerator, unit.denominator, cell));
    const auto metres = cell.to_double(scope) * (target.pose ? target.pose->scale : 1.0);
    const auto margin = std::max(1.0, std::ceil(paint_outline_search_reach_metres / metres));
    if (!(margin < 0x1p63))
        require(exact_status::overflow);
    require(window_cells(local, target.frame, static_cast<std::int64_t>(margin), halo));
    membership_rect covered;
    require(world_of(halo, target.frame, covered));
    if (paint.pose && (!target.pose || pose_terms(*paint.pose) != pose_terms(*target.pose)))
        require(local_search_rectangle(covered, *paint.pose, target.pose, covered));
    surface_slot_rect cells;
    require(covering_cells(covered, paint.frame, cells));
    return cells;
}

} // namespace khaoz::worlddata::map
