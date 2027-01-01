#include "scene_roofs.hpp"

#include "effective_roofs.hpp"
#include "scene_metadata.hpp"
#include "scene_owners.hpp"

#include <algorithm>

namespace khaoz::worlddata::map {

bool scene_roofs::is_roof(std::string_view placement) const noexcept {
    return std::ranges::binary_search(roofs_, placement, ordinal_less{});
}

bool scene_roofs::is_missing(std::string_view name) const noexcept {
    return std::ranges::binary_search(missing_, name, ordinal_less{});
}

void scene_roof_names::add(std::span<const prefab_reference> names, scene_owners& owners, scene_scan& scan) {
    for (const auto& roof : names) {
        if (names_.contains(roof.id))
            continue;
        scan.count_roof_name(roof.id);
        names_.insert(owners.text(roof.id));
    }
}

scene_roofs scene_roof_names::finish(const prefab_set_records* prefabs, const scene_owners& owners) {
    std::vector<std::string_view> roofs;
    roofs.reserve(names_.size());
    for (auto name = names_.begin(); name != names_.end();) {
        if (owners.rows.contains({"Placement", *name})) {
            roofs.push_back(*name);
            name = names_.erase(name);
        } else {
            ++name;
        }
    }
    if (prefabs != nullptr && !names_.empty())
        visit_gone_placements(std::span(prefabs->instances), prefabs->transfers,
                              [this](std::string_view name) { names_.erase(name); });
    return {std::move(roofs), {names_.begin(), names_.end()}};
}

} // namespace khaoz::worlddata::map
