#include "scene_roofs.hpp"

#include "answer_errors.hpp"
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

void scene_roof_names::add(std::span<const prefab_reference> names, scene_scan& scan) {
    for (const auto& roof : names) {
        if (names_.contains(roof.id))
            continue;
        require(scan.retain_bytes(name_bytes));
        names_.emplace(roof.id);
    }
}

scene_roofs scene_roof_names::finish(const prefab_set_records* prefabs, const scene_owners& owners) const {
    scene_roofs made;
    made.roofs_.reserve(names_.size());
    for (const auto& name : names_)
        if (const auto row = owners.rows.find({"Placement", name}); row != owners.rows.end())
            made.roofs_.push_back(row->first.id);
    if (made.roofs_.size() == names_.size())
        return made;
    std::set<std::string_view> gone;
    if (prefabs != nullptr)
        gone = gone_placements(std::span(prefabs->instances), prefabs->transfers);
    made.missing_.reserve(names_.size() - made.roofs_.size());
    for (const auto& name : names_)
        if (!made.is_roof(name) && !gone.contains(name))
            made.missing_.push_back(name);
    return made;
}

} // namespace khaoz::worlddata::map
