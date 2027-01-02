#include "paint_window_search.hpp"

#include "answer_errors.hpp"
#include "composed_source.hpp"
#include "paint_regions.hpp"
#include "root_surfaces.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <tuple>

namespace khaoz::worlddata::map {
namespace {

auto pose_terms(const space_pose& pose) noexcept {
    return std::tie(pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale);
}

double world_cell(const fp::FpScope& scope, const paint_search_frame& target) {
    const auto unit = target.frame.lattice.cell_unit_metres;
    exact_value cell;
    require(exact_value::make(unit.numerator, unit.denominator, cell));
    return cell.to_double(scope) * (target.pose ? target.pose->scale : 1.0);
}

double cell_margin(double cell) { return std::max(1.0, std::ceil(paint_outline_search_reach_metres / cell)); }

double magnitude(scene_box box) noexcept {
    return std::max({std::abs(box.min_x), std::abs(box.max_x), std::abs(box.min_z), std::abs(box.max_z)});
}

double offset(const space_pose& pose) noexcept { return std::max(std::abs(pose.x), std::abs(pose.z)); }

double rounding(double magnitude_value) noexcept { return std::ldexp(std::max(1.0, magnitude_value), -18); }

paint_search_box widen(scene_box box, double pad) noexcept {
    constexpr double infinite = std::numeric_limits<double>::infinity();
    return {std::nextafter(box.min_x - pad, -infinite), std::nextafter(box.min_z - pad, -infinite),
            std::nextafter(box.max_x + pad, infinite), std::nextafter(box.max_z + pad, infinite)};
}

} // namespace

surface_slot_rect paint_search_cells(const membership_rect& window, const paint_search_frame& paint,
                                     const paint_search_frame& target) {
    auto local = window;
    if (target.pose)
        require(local_search_rectangle(window, *target.pose, {}, local));
    surface_slot_rect halo;
    const fp::FpScope scope;
    const auto margin = cell_margin(world_cell(scope, target));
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

std::optional<std::string_view> painted_floor(const root_surface* row) noexcept {
    const bool paints = row != nullptr && row->role == static_cast<std::uint8_t>(surface_role::paint_override);
    return paints && row->paint_target_surface_id ? std::optional<std::string_view>(*row->paint_target_surface_id)
                                                  : std::nullopt;
}

surface_slot_rect session_paint_cells(const ground_surface& paint, const ground_surface& target,
                                      const membership_rect& scope, const paint_window_search* world) {
    if (world == nullptr)
        return paint_search_cells(scope, {paint.frame, {}}, {target.frame, {}});
    return paint_search_cells(world->world, {paint.frame, world->pose_of(world->context, paint.id)},
                              {target.frame, world->pose_of(world->context, target.id)});
}

scene_box paint_search_box::extent() const noexcept {
    constexpr double infinite = std::numeric_limits<double>::infinity();
    return {min_x, -infinite, min_z, max_x, infinite, max_z};
}

bool turned_paint_search(const paint_search_frame& paint, const paint_search_frame& target) noexcept {
    return (paint.pose && paint.pose->yaw_radians != 0) || (target.pose && target.pose->yaw_radians != 0);
}

paint_search_box painted_patch_box(surface_slot_rect cells, const paint_search_frame& paint,
                                   const paint_search_frame& target) {
    constexpr space_pose identity{0, 0, 0, 0, 1};
    const auto placed = paint.pose.value_or(target.pose.value_or(identity));
    const auto result = scene_rectangle({cells.min_x, cells.min_z, cells.max_x, cells.max_z}, paint.frame,
                                        {placed.x, placed.y, placed.z, placed.yaw_radians, placed.scale});
    if (const auto* error = std::get_if<refusal>(&result))
        reject(*error);
    if (const auto* error = std::get_if<exact_status>(&result))
        require(*error);
    const auto raw = std::get<scene_box>(result);
    const fp::FpScope scope;
    const auto cell = world_cell(scope, target);
    const auto margin = cell_margin(cell);
    const auto pad = std::isfinite(margin) ? (margin + 1) * cell : paint_outline_search_reach_metres + cell;
    const auto limit = std::max({magnitude(raw), offset(placed), offset(target.pose.value_or(identity))});
    return widen(raw, (turned_paint_search(paint, target) ? 2 * pad : pad) + rounding(limit + pad));
}

scene_box paint_index_window(const membership_rect& window, bool turned) {
    const fp::FpScope scope;
    auto box = paint_search_box{window.minimum.x.to_double(scope), window.minimum.z.to_double(scope),
                                window.maximum.x.to_double(scope), window.maximum.z.to_double(scope)}
                   .extent();
    // The two projections box a turned rectangle, so their excess grows with the scope.
    const auto projection = turned ? box.max_x - box.min_x + box.max_z - box.min_z : 0;
    return widen(box, projection + rounding(magnitude(box) + projection)).extent();
}

} // namespace khaoz::worlddata::map
