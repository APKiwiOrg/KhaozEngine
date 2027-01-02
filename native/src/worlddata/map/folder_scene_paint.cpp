#include "folder_scene_owners.hpp"

#include "answer_errors.hpp"
#include "paint_window_search.hpp"
#include "surface_ranges.hpp"

#include <cstdint>
#include <optional>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {
row_answer<std::optional<scene_paint_floor>> folder_scene_owners::paint_floor(std::string_view id) {
    std::optional<scene_paint_floor> found;
    const auto owned = named({"Surface", id});
    if (const auto* missing = std::get_if<not_loaded>(&owned))
        return *missing;
    if (const auto& brought = std::get<std::optional<owned_row>>(owned)) {
        const auto& floors = brought->part->paint.floors();
        if (const auto floor = floors.find(id); floor != floors.end())
            found = paint_floor_of(brought->part->made, floor->second);
        return found;
    }
    const auto own = ground_.surface(id);
    if (const auto* missing = std::get_if<not_loaded>(&own))
        return *missing;
    if (const auto* floor = std::get<const map_surface*>(own)) {
        const auto pose = ground_.pose({"Surface", id});
        if (const auto* missing = std::get_if<not_loaded>(&pose))
            return *missing;
        found = paint_floor_of(*floor, std::get<const standalone_transform*>(pose));
    }
    return found;
}

row_answer<std::vector<scene_painter>> folder_scene_owners::painters_near(const scene_box& box) {
    const auto beside = ground_.paint_beside(box);
    if (const auto* unread = std::get_if<not_loaded>(&beside))
        return *unread;
    not_loaded missing;
    std::vector<scene_painter> painters;
    std::uint64_t bytes = 0;
    const auto floor_named = [&](std::string_view id) -> std::optional<scene_paint_floor> {
        const auto answer = paint_floor(id);
        if (const auto* more = std::get_if<not_loaded>(&answer)) {
            missing.add(*more);
            return std::nullopt;
        }
        return std::get<std::optional<scene_paint_floor>>(answer);
    };
    const auto begin = [&](const scene_paint_floor& paint, std::string_view under) -> scene_painter* {
        const auto target = floor_named(under);
        if (!target)
            return nullptr;
        list_room(bytes += 3 * sizeof(scene_painter));
        painters.push_back({paint, *target, {}});
        return &painters.back();
    };
    const auto add = [&](scene_painter& painter, patch_key_view key, const surface_patch& patch,
                         const surface_patch* original) {
        surface_slot_rect cells{};
        require(patch_cells(patch.data(), cells));
        list_room(bytes += 3 * sizeof(scene_painter::patch));
        painter.patches.push_back({key, cells, original});
    };
    for (const auto square : std::get<std::vector<square_place>>(beside)) {
        if (const auto* here = ground_.ground(square)) {
            std::optional<std::string_view> last;
            scene_painter* painter = nullptr;
            for (const auto& patch : here->patches) {
                const auto key = patch->key();
                if (last != key.surface_id) {
                    last = key.surface_id;
                    const auto floor = floor_named(key.surface_id);
                    const auto under = floor ? painted_floor(floor->native) : std::nullopt;
                    painter = under ? begin(*floor, *under) : nullptr;
                }
                if (painter != nullptr)
                    add(*painter, key, patch->patch, nullptr);
            }
        }
        const auto* part = at(square);
        if (part == nullptr)
            continue;
        for (const auto& [id, floor] : part->paint.floors()) {
            if (floor.patches.empty() || floor.target.empty())
                continue;
            auto* painter = begin(paint_floor_of(part->made, floor), floor.target);
            if (painter == nullptr)
                continue;
            for (const auto& patch : floor.patches) {
                const auto key = patch.geometry->data().key;
                add(*painter, {id, key.slot_x, key.slot_z}, *patch.geometry, patch.geometry);
            }
        }
    }
    if (missing.any())
        return missing;
    return painters;
}

row_answer<std::vector<const folder_patch*>>
folder_scene_owners::where_they_paint(row_answer<std::vector<const folder_patch*>> found, const scene_box& box,
                                      const membership_rect* search) {
    auto* patches = std::get_if<std::vector<const folder_patch*>>(&found);
    if (patches == nullptr)
        return found;
    not_loaded missing;
    const auto lies_elsewhere = [&](const folder_patch* patch) {
        if (!patch->paint_without_transform)
            return false;
        const auto own = ground_.surface(patch->key().surface_id);
        if (const auto* more = std::get_if<not_loaded>(&own)) {
            missing.add(*more);
            return false;
        }
        const auto paint = paint_floor_of(*std::get<const map_surface*>(own), nullptr);
        const auto under = paint_floor(painted_floor(paint.native).value());
        if (const auto* more = std::get_if<not_loaded>(&under)) {
            missing.add(*more);
            return false;
        }
        const auto& target = std::get<std::optional<scene_paint_floor>>(under);
        if (!target || !target->search.pose)
            return false;
        surface_slot_rect cells{};
        require(patch_cells(patch->patch.data(), cells));
        if (search != nullptr)
            return !paint_search_cells(*search, paint.search, target->search).overlaps(cells);
        const auto& pose = *target->search.pose;
        const auto lies =
            scene_value(scene_rectangle({cells.min_x, cells.min_z, cells.max_x, cells.max_z}, paint.search.frame,
                                        {pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale}));
        return !touches(box, lies);
    };
    std::erase_if(*patches, lies_elsewhere);
    if (missing.any())
        return missing;
    return found;
}

} // namespace khaoz::worlddata::map
