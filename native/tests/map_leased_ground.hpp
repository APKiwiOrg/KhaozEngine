#pragma once

#include "worlddata/map/composed_source.hpp"
#include "worlddata/map/leased_ground.hpp"
#include "worlddata/map/scene_native.hpp"

#include <memory>
#include <optional>
#include <span>
#include <utility>
#include <vector>

namespace map_leased_ground {

namespace map = khaoz::worlddata::map;

/// A composed source on the floors of a generation, on all of them without rows.
inline map::lattice_result<map::composed_source> composed(map::map_lease lease, map::effective_source_input input,
                                                          std::shared_ptr<const void> owner,
                                                          std::optional<std::span<const std::size_t>> rows = {}) {
    const auto held = std::make_shared<const map::map_lease>(std::move(lease));
    const auto ground = std::make_shared<const map::leased_ground>(held);
    const auto every = ground->every_floor();
    std::vector<const map::map_surface*> chosen;
    if (rows)
        for (const auto rank : *rows)
            chosen.push_back(every.at(rank));
    return map::composed_source::build({ground, rows ? chosen : every, !rows}, input, std::move(owner));
}

inline map::scene_native_result native(map::map_lease lease, std::span<const map::patch_key_view> needed,
                                       const map::scene_native_limits& limits, map::scene_native_work& work,
                                       map::scene_acquisition_admission* shared = nullptr,
                                       map::scene_acquisition_admission::workspace* workspace = nullptr,
                                       map::scene_dependency_store* dependencies = nullptr) {
    const auto held = std::make_shared<const map::map_lease>(std::move(lease));
    return map::acquire_scene_native(std::make_shared<const map::leased_ground>(held), *held->picture().root, needed,
                                     limits, work, shared, workspace, dependencies);
}

} // namespace map_leased_ground
