#pragma once

#include "worlddata/map/scene_demand.hpp"
#include "worlddata/map/scene_manifest.hpp"
#include "worlddata/map/scene_source.hpp"

#include <cstddef>
#include <memory>
#include <string>
#include <vector>

namespace khaoz::worlddata::map::test_folder {

/// The plants that grow in a window, and everything that the window took for them.
struct grown_plants {
    /// How the window ended, its chunks and every plant in them.
    std::vector<std::string> plants;
    /// Who can keep plants out, what it stands on, and what the scene read for it, in the order of the names.
    std::vector<std::string> needs;
    std::size_t chunks = 0;
    std::size_t complete = 0;
    std::size_t grown = 0;
    /// Counted work of which a folder never has more.
    std::size_t owner_candidates = 0;
    std::size_t clearance_candidates = 0;
};

/// Plans a window, reads its scene and grows every chunk of it, as the window of a game does.
[[nodiscard]] grown_plants plants_of(const scene_manifest& manifest, const std::shared_ptr<const scene_source>& source,
                                     const scene_scope& scope);

} // namespace khaoz::worlddata::map::test_folder
