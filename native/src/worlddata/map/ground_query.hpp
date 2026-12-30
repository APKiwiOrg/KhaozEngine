#pragma once

#include "ground_shape.hpp"

namespace khaoz::worlddata::map {

enum class answer_status : std::uint8_t { hit, none, not_representable };

struct ground_answer {
    answer_status status;
    std::uint32_t face;
    exact_value height;
};

struct face_height {
    std::uint32_t face;
    exact_value height;
};

struct cell_answer {
    answer_status status;
    std::size_t count;
};

struct parent_triangle {
    std::int32_t cell;
    std::uint8_t parent;
};

struct face_answer {
    answer_status status;
    std::uint32_t face;
};

/// The refusal of MapSurfaceCompiler.ExactHeight for a height that no exact value holds.
[[nodiscard]] refusal ground_height_refusal(const ground_shape_view& shape) noexcept;

/// Evaluates one face with the interval predicate and wide height arithmetic.
[[nodiscard]] ground_answer ground_face_reference(const fp::FpScope& scope, const exact_point& a, const exact_point& b,
                                                  const exact_point& c, exact_xz point, surface_role role) noexcept;

/// MapSurfaceCompiler.ExactHeight for many points: each gets the first face in key order that holds it.
void ground_heights(const ground_shape_view& shape, std::span<const exact_xz> points,
                    std::span<ground_answer> answers) noexcept;
struct ground_face_run {
    std::uint32_t first;
    std::uint32_t count;
};

/// Every face of the run that holds the point, in key order. Writes what fits and counts all.
[[nodiscard]] cell_answer ground_run_heights(const ground_shape_view& shape, ground_face_run run, exact_xz point,
                                             std::span<face_height> into) noexcept;
/// The same for the faces of one slot cell, in a shape with a table.
[[nodiscard]] cell_answer ground_cell_heights(const ground_shape_view& shape, std::int32_t cell, exact_xz point,
                                              std::span<face_height> into) noexcept;
/// MapFoliagePatchFaces.Face: the child of a parent triangle at a point, its first child when none holds it.
[[nodiscard]] face_answer ground_parent_face(const ground_shape_view& shape, parent_triangle which,
                                             exact_xz point) noexcept;
/// MapFoliagePatchFaces.IntersectsHeight.
[[nodiscard]] bool ground_meets_height(const ground_shape_view& shape, exact_value low, exact_value high) noexcept;

} // namespace khaoz::worlddata::map
