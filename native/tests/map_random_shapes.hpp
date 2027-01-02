#pragma once

#include "worlddata/map/folder_pages.hpp"

#include <cstddef>
#include <map>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {
class scene_generation;
}

namespace map_random {

class row;

using shape_index = std::map<std::string, std::string, std::less<>>;
using incoming_index = std::map<std::string, khaoz::worlddata::map::short_digest, std::less<>>;

[[nodiscard]] shape_index authored_shapes(const row& document, const khaoz::worlddata::map::scene_generation& scene);

struct reach_changes {
    std::size_t stale_thing = 0;
    std::map<std::string, std::size_t, std::less<>> extra_things;
    bool stale_reach = false;
    bool extra_reach = false;
};

[[nodiscard]] reach_changes compare_reach(const shape_index& before_shapes, const incoming_index& before,
                                          const shape_index& after_shapes, const incoming_index& after,
                                          bool reach_changed);

} // namespace map_random
