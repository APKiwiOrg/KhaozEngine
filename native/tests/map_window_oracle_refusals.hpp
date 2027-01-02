#pragma once

#include "map_window_oracle.hpp"

#include "worlddata/map/scene_acquisition.hpp"

namespace map_window_oracle {

inline bool valid_window_refusal(refusal_reason reason) {
    return reason == refusal_reason::work_capacity_exceeded || reason == refusal_reason::geometry_not_representable ||
           reason == refusal_reason::terrain_corner_owner_ambiguous;
}

inline bool valid_window_refusal(scoped_scene_status status) {
    return status == scoped_scene_status::capacity_exceeded || status == scoped_scene_status::not_representable;
}

} // namespace map_window_oracle
