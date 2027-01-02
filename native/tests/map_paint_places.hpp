#pragma once

#include "map_both_formats.hpp"
#include "map_ground_searches.hpp"

#include "worlddata/map/answer_errors.hpp"
#include "worlddata/map/paint_window_search.hpp"
#include "worlddata/map/scene_bounds.hpp"
#include "worlddata/map/scene_capture_checks.hpp"
#include "worlddata/map/scene_paint.hpp"
#include "worlddata/map/surface_ranges.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>
#include <limits>
#include <map>
#include <memory>
#include <numbers>
#include <optional>
#include <set>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

/// A patch of paint without a transform, whose floor has one.
struct moved_paint {
    paint_search_frame paint;
    paint_search_frame target;
    surface_slot_rect cells;

    [[nodiscard]] bool found_in(const membership_rect& window) const {
        return paint_search_cells(window, paint, target).overlaps(cells);
    }
    [[nodiscard]] scene_box box() const {
        const auto& pose = filled(target.pose);
        return scene_value(scene_rectangle({cells.min_x, cells.min_z, cells.max_x, cells.max_z}, paint.frame,
                                           {pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale}));
    }
};

using moved_paints = std::map<scene_dependency_key, moved_paint, scene_key_less>;

/// All such paint of a map, by the rows of format 9, which outlive it.
inline moved_paints moved_paint_of(const scene_generation& nine) {
    constexpr double far = 1e6;
    membership_rect everywhere;
    require(scope_rectangle(scope_of({-far, -far, far, far}).surfaces, everywhere));
    moved_paints found;
    for (const auto& [paint, target, patches] : nine.painters_near(everywhere)) {
        if (paint.native == nullptr || paint.search.pose || !target.search.pose)
            continue;
        for (const auto& patch : patches) {
            const auto name = scene_patch_id(patch.key);
            found.emplace(nine.row({"Patch", name})->key, moved_paint{paint.search, target.search, patch.cells});
        }
    }
    return found;
}

using outline = std::array<std::array<double, 2>, 4>;

/// The corners of some cells where their floor really stands.
inline outline outline_of(surface_slot_rect cells, const paint_search_frame& floor) {
    membership_rect area;
    require(world_of(cells, floor.frame, area));
    const fp::FpScope fp;
    const auto pose = floor.pose.value_or(space_pose{0, 0, 0, 0, 1});
    const auto sine = std::sin(pose.yaw_radians), cosine = std::cos(pose.yaw_radians);
    const std::array x{area.minimum.x.to_double(fp), area.maximum.x.to_double(fp)};
    const std::array z{area.minimum.z.to_double(fp), area.maximum.z.to_double(fp)};
    const auto corner = [&](double at_x, double at_z) {
        return std::array{pose.x + pose.scale * (cosine * at_x + sine * at_z),
                          pose.z + pose.scale * (cosine * at_z - sine * at_x)};
    };
    return {corner(x[0], z[0]), corner(x[1], z[0]), corner(x[1], z[1]), corner(x[0], z[1])};
}

/// The widest strip between two outlines along a side of one of them. They meet when it is not wider than nothing.
inline double strip_between(const outline& a, const outline& b) {
    double widest = -std::numeric_limits<double>::infinity();
    for (const auto* of : {&a, &b})
        for (std::size_t at = 0; at < of->size(); ++at) {
            const auto& from = of->at(at);
            const auto& to = of->at((at + 1) % of->size());
            const auto length = std::hypot(to[0] - from[0], to[1] - from[1]);
            const auto along = [&](const outline& corners) {
                std::array<double, 4> places{};
                std::ranges::transform(corners, places.begin(), [&](const auto& corner) {
                    return ((to[0] - from[0]) * corner[1] - (to[1] - from[1]) * corner[0]) / length;
                });
                return std::ranges::minmax(places);
            };
            const auto first = along(a), second = along(b);
            widest = std::max({widest, first.min - second.max, second.min - first.max});
        }
    return widest;
}

/// The turn of the floor, the turn of the paint and the angle between them are all no multiple of 90 degrees.
inline bool crossed(const paint_search_frame& paint, const paint_search_frame& target) {
    const auto turn = [](const paint_search_frame& floor) { return floor.pose ? floor.pose->yaw_radians : 0.0; };
    const auto slanted = [](double angle) { return std::abs(std::remainder(angle, std::numbers::pi / 2)) > 1e-6; };
    return slanted(turn(target)) && slanted(turn(paint)) && slanted(turn(paint) - turn(target));
}

/// The one reason for which a folder may lack paint of format 9: the three angles are crossed and the paint touches no
/// cell that the window searches on the painted floor. Any other paint stays in the answer, and a comparison with a
/// folder that lacks it is red.
/// A searched cell is a cell of the painted floor: one under the upright box of the window in the metres of that floor,
/// or one of the border around it, which is as many cells wide as 0.3125 m take, and one at least.
class crossed_paint {
  public:
    /// The pieces of such paint, by who brings them.
    using pieces = std::map<std::string_view, std::set<std::string>>;

    explicit crossed_paint(const both_formats& map) : map_(map) {}

    /// What format 9 finds near a window, without what these angles alone bring there.
    [[nodiscard]] std::vector<scene_painter> without(std::vector<scene_painter> painters,
                                                     const membership_rect& window) const {
        std::optional<std::set<patch_place>> folder;
        for (auto& [paint, target, patches] : painters) {
            if (!crossed(paint.search, target.search))
                continue;
            const auto taken = paint_search_cells(window, paint.search, target.search);
            const auto searched = outline_of(paint_search_cells(window, target.search, target.search), target.search);
            const auto brought_by = name_of(paint);
            const auto& lattice = paint.search;
            std::erase_if(patches, [&](const scene_painter::patch& patch) {
                constexpr double rounding = 0.001;
                if (!patch.cells.overlaps(taken))
                    return false;
                if (!folder)
                    folder = found_by_the_folder(window);
                const auto place = place_of_patch(patch.key);
                if (folder->contains(place) || strip_between(outline_of(patch.cells, lattice), searched) < rounding)
                    return false;
                pieces_[brought_by].insert(text_of(place));
                return true;
            });
        }
        return painters;
    }
    [[nodiscard]] const pieces& left_out() const noexcept { return pieces_; }

    static constexpr std::array<std::string_view, 3> names{"the map", "a building", "an object"};

  private:
    [[nodiscard]] std::string_view name_of(const scene_paint_floor& paint) const {
        if (!paint.owner)
            return names[0];
        return map_.nine->owner(filled(paint.owner))->instance != nullptr ? names[1] : names[2];
    }
    [[nodiscard]] std::set<patch_place> found_by_the_folder(const membership_rect& window) const {
        const auto folder = map_.ten();
        std::set<patch_place> found;
        for (const auto& painter : folder->painters_near(window))
            for (const auto& patch : painter.patches)
                found.insert(place_of_patch(patch.key));
        return found;
    }

    const both_formats& map_;
    mutable pieces pieces_;
};

/// Format 9 as it is, without paint that only crossed angles bring.
class scene_without_crossed final : public scene_on_ground {
  public:
    scene_without_crossed(const both_formats& map, std::shared_ptr<const crossed_paint> crossed)
        : scene_on_ground(map.nine, map.nine->ground()), crossed_(std::move(crossed)) {}

    std::vector<scene_painter> painters_near(const membership_rect& window) const override {
        return crossed_->without(scene_on_ground::painters_near(window), window);
    }

  private:
    std::shared_ptr<const crossed_paint> crossed_;
};

} // namespace khaoz::worlddata::map::test_folder
