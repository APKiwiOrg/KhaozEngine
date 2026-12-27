#pragma once

#include "surface_pages.hpp"

namespace khaoz::worlddata::map::surface_detail {

struct ordered_page_rect {
    surface_slot_rect covers;
    std::int32_t manifest_index;
};

[[nodiscard]] std::optional<refusal> first_directory_overlap(std::string_view surface,
                                                             std::span<const ordered_page_rect> ordered);

} // namespace khaoz::worlddata::map::surface_detail
