#pragma once

#include "map_json_damage.hpp"
#include "worlddata/map/surface_pages.hpp"

#include <cstdint>
#include <string>

namespace map_page_trace {

/// A generated page with what the reader is asked to expect of it.
struct page_case {
    std::string surface;
    khaoz::worlddata::map::surface_slot_rect covers{};
    std::int32_t entries = 0;
    map_trace::tree root;
    std::string bytes;
};

/// A directory or index page of varied shape, damaged one to three times when asked.
[[nodiscard]] page_case rich_page(std::uint32_t seed, bool directory, bool damaged);

} // namespace map_page_trace
