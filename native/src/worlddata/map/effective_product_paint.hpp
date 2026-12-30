#pragma once

#include "effective_context.hpp"
#include "effective_seats.hpp"
#include "paint_regions.hpp"

namespace khaoz::worlddata::map {

using effective_product_paint_result = std::variant<std::vector<paint_region_set>, refusal, paint_capacity_refusal>;

/// Builds each sorted target from one complete or composed effective view.
[[nodiscard]] effective_product_paint_result
compile_effective_paint(const sealed_effective_context& context, const effective_product_source& source,
                        const space_query_limits& limits, std::size_t prepared_bytes, paint_face_work* scene_faces,
                        scene_surface_admission* admission) noexcept;

} // namespace khaoz::worlddata::map
