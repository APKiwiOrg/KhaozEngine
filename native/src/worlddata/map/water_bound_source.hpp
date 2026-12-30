#pragma once

#include "space_lower_cell.hpp"
#include "water_refinement.hpp"

#include <optional>
#include <string>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct water_bound_request {
    std::string_view footprint_id;
    const space_footprint& footprint;
    const bound_ref& bound;
    membership_rect area;
};

struct water_bound_gap {
    space_refinement_status status;
    space_refusal finding;
    std::string detail;
};

struct water_bound_faces {
    std::vector<water_bound_face> faces;
    std::vector<space_legacy_tag> compatibility;
};

using bound_source_result = std::variant<water_bound_faces, water_bound_gap>;

[[nodiscard]] bound_source_result read_water_bound_faces(const fp::FpScope& scope, const map_effective_view& view,
                                                         const water_bound_request& request,
                                                         const space_refinement_limits& limits,
                                                         water_work_meter* meter = nullptr,
                                                         scene_acquisition_admission::workspace* scene = nullptr);

} // namespace khaoz::worlddata::map
