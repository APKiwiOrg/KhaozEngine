#pragma once

#include "ground_shape.hpp"

namespace khaoz::worlddata::map {

using ground_paint_reserve = bool (*)(void*, bool has_faces, std::size_t bytes);

/// Compiles a borrowed paint source, keeping the compact layout only when retention is admitted.
[[nodiscard]] ground_shape_result compile_ground_paint_source(const validated_ground& ground, void* owner,
                                                              ground_paint_reserve reserve) noexcept;

} // namespace khaoz::worlddata::map
