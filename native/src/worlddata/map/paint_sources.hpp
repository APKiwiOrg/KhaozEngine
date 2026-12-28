#pragma once

#include "paint_preparation.hpp"
#include "paint_work.hpp"

namespace khaoz::worlddata::map::paint {

struct source {
    std::string_view id;
    std::int32_t priority;
    paint_coverage material;
    polygon points;
    bounds box;
};

struct source_input {
    const effective_surface* surface;
    const surface_patch* patch;
};

std::optional<resource_pose> pose_of(const effective_surface& surface) noexcept;
surface_triangle triangle_of(const ground_shape_view& shape, const ground_face& face) noexcept;
const surface_patch& acquired(const space_patch_read& read);
std::pmr::vector<source> capture_sources(const fp::FpScope& scope, std::span<const source_input> inputs,
                                         arithmetic& math, work& charges, preparation_bytes& bytes,
                                         std::pmr::memory_resource& memory);

} // namespace khaoz::worlddata::map::paint
