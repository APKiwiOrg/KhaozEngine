#include "scene_ground_search.hpp"

#include "answer_errors.hpp"
#include "composed_source.hpp"
#include "filled.hpp"
#include "lattice_answer.hpp"
#include "scene_source.hpp"
#include "surface_ranges.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <limits>

namespace khaoz::worlddata::map {

scene_ground_search::scene_ground_search(const scene_source& source, const space_scope& window, bool placed)
    : source_(source), window_(window), placed_(placed) {
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    require(scope_rectangle(window, extent_));
    const fp::FpScope fp;
    own_ = {extent_.minimum.x.to_double(fp), -infinity, extent_.minimum.z.to_double(fp),
            extent_.maximum.x.to_double(fp), infinity,  extent_.maximum.z.to_double(fp)};
}

bool scene_ground_search::includes_paint() const noexcept {
    return std::ranges::find(window_.roles, surface_role::paint_override) != window_.roles.end();
}

scene_box scene_ground_search::box(double search_reach, bool posed_floors) const noexcept {
    if (placed_)
        return own_;
    const auto half = posed_floors ? std::max(own_.max_x - own_.min_x, own_.max_z - own_.min_z) / 2 : 0;
    // A double loses metres there when the place of a turned floor is taken from it.
    const auto farthest =
        std::max({std::abs(own_.min_x), std::abs(own_.max_x), std::abs(own_.min_z), std::abs(own_.max_z)});
    const auto lost = farthest / 0x1p48;
    const auto more = search_reach + half + (lost > 1 ? lost : 0);
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    const auto down = [&](double edge) { return std::nextafter(edge - more, -infinity); };
    const auto up = [&](double edge) { return std::nextafter(edge + more, infinity); };
    return {down(own_.min_x), own_.min_y, down(own_.min_z), up(own_.max_x), own_.max_y, up(own_.max_z)};
}

bool scene_ground_search::finds(const scene_resource& row) const {
    const auto kind = row.key.kind;
    if (kind != "Surface" && kind != "Record" && kind != "Patch")
        return false;
    if (touches(own_, filled(row.bounds)))
        return true;
    if (placed_ || kind != "Patch")
        return false;
    const auto patch = source_.patch(row.key.id);
    return patch && patch->cells.overlaps(cells(patch->key.surface_id));
}

scene_row_filter scene_ground_search::filter() const noexcept {
    return {this, [](const void* context, const scene_resource& row) {
                return static_cast<const scene_ground_search*>(context)->finds(row);
            }};
}

const surface_slot_rect& scene_ground_search::cells(std::string_view surface) const {
    if (surface != floor_) {
        auto local = extent_;
        if (const auto* stands = source_.pose({"Surface", surface})) {
            const auto& pose = stands->pose;
            require(scope_rectangle(
                lattice_value(composed_local_scope(window_, {pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale})),
                local));
        }
        require(window_cells(local, source_.surface(surface)->ground.frame, cells_));
        floor_ = surface;
    }
    return cells_;
}

} // namespace khaoz::worlddata::map
