#include "scene_ground_search.hpp"

#include "answer_errors.hpp"
#include "composed_source.hpp"
#include "filled.hpp"
#include "lattice_answer.hpp"
#include "scene_generation.hpp"
#include "surface_ranges.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <limits>

namespace khaoz::worlddata::map {

scene_ground_search::scene_ground_search(const scene_generation& source, const space_scope& window, bool placed)
    : source_(source), window_(window), placed_(placed) {
    constexpr auto infinity = std::numeric_limits<double>::infinity();
    require(scope_rectangle(window, extent_));
    const fp::FpScope fp;
    own_ = {extent_.minimum.x.to_double(fp), -infinity, extent_.minimum.z.to_double(fp),
            extent_.maximum.x.to_double(fp), infinity,  extent_.maximum.z.to_double(fp)};
}

scene_box scene_ground_search::box() const noexcept {
    if (placed_)
        return own_;
    // The search looks up to two cells beside the window, on a turned floor in the box of the turned window, and a
    // float can miss by less than a metre.
    const auto& native = source_.native();
    const auto half = native.posed_floors ? std::max(own_.max_x - own_.min_x, own_.max_z - own_.min_z) / 2 : 0;
    const auto more = 1 + 3 * native.widest_cell + half;
    return {own_.min_x - more, own_.min_y, own_.min_z - more, own_.max_x + more, own_.max_y, own_.max_z + more};
}

bool scene_ground_search::finds(const scene_resource& row) {
    const auto kind = row.key.kind;
    if (kind != "Surface" && kind != "Record" && kind != "Patch")
        return false;
    if (touches(own_, filled(row.bounds)))
        return true;
    if (placed_ || kind != "Patch")
        return false;
    const auto& patches = source_.native().patches;
    const auto at = patches.find(row.key.id);
    return at != patches.end() && at->second->cells.overlaps(cells(at->second->key.surface_id));
}

const surface_slot_rect& scene_ground_search::cells(std::string_view surface) {
    const auto [at, fresh] = cells_.try_emplace(surface);
    if (fresh) {
        auto local = extent_;
        const auto& poses = source_.native().poses;
        if (const auto stands = poses.find({"Surface", surface}); stands != poses.end()) {
            const auto& pose = stands->second->pose;
            require(scope_rectangle(
                lattice_value(composed_local_scope(window_, {pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale})),
                local));
        }
        require(window_cells(local, source_.lease().surface(surface)->ground.frame, at->second));
    }
    return at->second;
}

} // namespace khaoz::worlddata::map
