#pragma once

#include "map_random_world.hpp"
#include "worlddata/map/folder_names.hpp"
#include "worlddata/map/scene_generation.hpp"

#include <algorithm>
#include <set>
#include <span>
#include <string>
#include <vector>

namespace map_random {

inline std::vector<khaoz::worlddata::map::scene_box> edit_bounds(const khaoz::worlddata::map::scene_generation& before,
                                                                 const khaoz::worlddata::map::scene_generation& after,
                                                                 const map_edit& edit) {
    using namespace khaoz::worlddata::map;
    std::set<scene_dependency_key, scene_key_less> keys, explicit_keys;
    for (const auto& edited : edit.subjects) {
        const scene_dependency_key subject{edited.kind, edited.id};
        keys.insert(subject);
        explicit_keys.insert(subject);
        const auto owner_name = std::string(subject.kind) + ":" + std::string(subject.id);
        for (const auto* scene : {&before, &after})
            if (const auto owner = scene->contents().owners.find(owner_name); owner != scene->contents().owners.end())
                keys.insert(owner->second.resources.begin(), owner->second.resources.end());
    }
    std::vector<scene_box> bounds;
    for (const auto* scene : {&before, &after}) {
        const auto found = [&](scene_dependency_key key) {
            const auto row = scene->contents().rows.find(key);
            if (row == scene->contents().rows.end())
                return;
            if (const auto& area = row->second.bounds; area)
                bounds.push_back(*area);
        };
        for (const auto key : keys) {
            if (!explicit_keys.contains(key) &&
                (key.kind == "RoofLink" || key.kind == "RoofGroup" || key.kind == "Storey"))
                continue;
            if (key.kind == "Surface")
                if (const auto rows = scene->native().by_surface.find(key.id);
                    rows != scene->native().by_surface.end()) {
                    for (const auto* row : rows->second)
                        found({"Patch", scene_patch_id(row->key.view())});
                    continue;
                }
            if (key.kind == "Record")
                if (const auto record = scene->native().records.find(key.id); record != scene->native().records.end()) {
                    found({"Patch", scene_patch_id(record->second)});
                    continue;
                }
            found(key);
        }
    }
    return bounds;
}

inline bool affected_window(std::span<const khaoz::worlddata::map::scene_box> bounds, square place) {
    constexpr auto metres = khaoz::worlddata::map::square_metres;
    const auto x = static_cast<double>(place.x) * metres;
    const auto z = static_cast<double>(place.z) * metres;
    return std::ranges::any_of(bounds, [&](const auto& box) {
        return box.max_x >= x && box.max_z >= z && box.min_x < x + metres && box.min_z < z + metres;
    });
}

} // namespace map_random
