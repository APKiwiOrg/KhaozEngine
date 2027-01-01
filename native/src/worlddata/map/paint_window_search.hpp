#pragma once

#include "space_effective_view.hpp"
#include "surface_ranges.hpp"

#include <optional>
#include <string_view>

namespace khaoz::worlddata::map {

struct paint_search_frame {
    ground_frame frame;
    std::optional<space_pose> pose;
};

struct paint_window_search {
    const membership_rect& world;
    const void* context;
    std::optional<space_pose> (*pose_of)(const void* context, std::string_view id) noexcept;
};

[[nodiscard]] surface_slot_rect paint_search_cells(const membership_rect& window, const paint_search_frame& paint,
                                                   const paint_search_frame& target);

} // namespace khaoz::worlddata::map
