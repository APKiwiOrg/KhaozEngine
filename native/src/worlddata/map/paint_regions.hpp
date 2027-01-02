#pragma once

#include "ground_shape.hpp"
#include "space_effective_view.hpp"

#include <cstddef>
#include <limits>
#include <optional>
#include <string>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

// The fade of soft paint and one step of its edge.
inline constexpr double paint_outline_search_reach_metres = 0.3125;

struct paint_region {
    std::int64_t slot_x;
    std::int64_t slot_z;
    std::uint16_t primitive;
    std::uint8_t parent;
    std::uint16_t child;
    std::string paint_id;
    std::int32_t priority;
    paint_coverage material;
    std::vector<exact_point> polygon;
};

struct paint_region_set {
    std::string target;
    std::vector<paint_region> regions;
    std::string digest;
    std::size_t retained_bytes = 0;
    std::size_t peak_bytes = 0;
};

class scene_acquisition_admission;

struct paint_face_work {
    std::uint64_t limit;
    std::uint64_t admitted = 0;
    scene_acquisition_admission* shared = nullptr;
};

struct paint_allowance {
    const refusal* acquired_capacity = nullptr;
    std::size_t prepared_bytes = std::numeric_limits<std::size_t>::max();
    std::size_t previously_retained = 0;
    std::optional<std::size_t> original_input_rows{};
    paint_face_work* scene_faces = nullptr;
};

struct paint_capacity_refusal {
    refusal first;
    refusal capacity;
};

using paint_region_result = std::variant<paint_region_set, refusal, paint_capacity_refusal>;

[[nodiscard]] paint_region_result compile_paint_regions(const map_effective_view& view, std::string_view target,
                                                        const space_refinement_limits& limits = {},
                                                        paint_allowance allowance = {}) noexcept;

} // namespace khaoz::worlddata::map
