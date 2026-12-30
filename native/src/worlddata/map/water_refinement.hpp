#pragma once

#include "posed_surface.hpp"
#include "space_refusal.hpp"
#include "support_selection.hpp"
#include "water_polygon.hpp"
#include "water_work.hpp"

#include <optional>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct water_bound_face {
    support_face_key key;
    surface_triangle vertices;
};

struct water_refinement_source {
    std::span<const water_bound_face> lower;
    std::optional<std::span<const water_bound_face>> upper;
    std::span<const wide_xz> boundary;
};

struct water_refined_face {
    const water_bound_face* lower;
    const water_bound_face* upper;
    std::vector<wide_xz> polygon;
};

struct water_refined_area {
    std::vector<water_refined_face> faces;
    wide_rational cell_area;
    wide_rational lower_area;
    std::optional<wide_rational> upper_area;
    std::optional<wide_rational> separation;
};

using water_refinement_failure = refused_status<space_refinement_status>;
using water_refinement_result = std::variant<water_refined_area, water_refinement_failure>;

[[nodiscard]] wide_rational water_wide_height(water_exact_storage& storage, const surface_triangle& face,
                                              const wide_xz& point);

[[nodiscard]] water_refinement_result refine_water_cell(water_exact_storage& retained, water_refinement_source source,
                                                        const space_refinement_limits& limits,
                                                        water_pair_budget& pairs);

} // namespace khaoz::worlddata::map
