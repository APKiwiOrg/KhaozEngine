#pragma once

#include "water_bound_source.hpp"

#include <optional>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

struct water_bound_read {
    space_refinement_status status = space_refinement_status::complete;
    water_bound_faces geometry;
    std::vector<patch_key_view> patches;
    std::optional<ground_frame> frame;
    std::optional<std::string_view> surface;
    std::optional<water_bound_gap> gap;
};

[[nodiscard]] water_bound_read read_water_bound(const fp::FpScope& scope, const map_effective_view& view,
                                                const water_bound_request& request,
                                                const space_refinement_limits& limits, water_work_meter& meter,
                                                bool upper);

} // namespace khaoz::worlddata::map
