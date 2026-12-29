#pragma once

#include "terrain_mesh.hpp"
#include "terrain_partition.hpp"

#include "worlddata/common/sha256.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <memory_resource>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct terrain_window_input {
    std::shared_ptr<scene_acquisition_admission> owned_admission;
    std::shared_ptr<const scene_acquisition_admission::retention> ownership;
    map_effective_view acquired;
    const scene_acquisition_admission* admission;
    terrain_canonical canonical;
    std::pmr::vector<terrain_covered_face> coverage;

    std::uint64_t retained_bytes;
    std::uint64_t peak_bytes;
};

struct terrain_window_part {
    terrain_sheet sheet;
    submission_anchor anchor;
    std::array<double, 6> bounds;
    std::size_t vertex_first;
    std::size_t vertex_count;
    std::size_t face_first;
    std::size_t face_count;
    digest256 content_stamp;
    digest256 dependency_stamp;
};

struct terrain_window_mesh {
    std::shared_ptr<const scene_acquisition_admission::retention> ownership;
    terrain_mesh_rows mesh;
    std::pmr::vector<terrain_window_part> parts;
    std::uint64_t retained_bytes;
    std::uint64_t peak_bytes;
    std::uint64_t prepared_faces;
};

using terrain_window_input_result = std::variant<terrain_window_input, refusal>;
using terrain_window_result = std::variant<terrain_window_mesh, refusal>;

[[nodiscard]] digest256 terrain_part_content_stamp(const terrain_mesh_rows& rows, submission_anchor anchor);
[[nodiscard]] std::pmr::vector<digest256> terrain_outline_stamps(const terrain_outlines& outlines,
                                                                 std::pmr::memory_resource& memory);
[[nodiscard]] digest256 terrain_part_dependency_stamp(const terrain_window_input& window, terrain_mesh_view inputs,
                                                      std::span<const terrain_drawable_row> order,
                                                      const terrain_outlines& outlines,
                                                      std::span<const digest256> outline_hashes);

/// Prepares canonical geometry and borrows published paint identities through material preflight.
[[nodiscard]] terrain_window_input_result
prepare_terrain_window(const map_effective_view& view, std::span<const paint_region_set> paint,
                       const scene_acquisition_admission& scene,
                       std::pmr::memory_resource& memory = *std::pmr::get_default_resource()) noexcept;

/// Refines the preflighted window using the same admission that holds the input and its palette.
[[nodiscard]] terrain_window_result
mesh_terrain_window(const terrain_window_input& input, const scene_acquisition_admission& scene,
                    std::pmr::memory_resource& memory = *std::pmr::get_default_resource()) noexcept;

/// Starts a window with an admission owned by its prepared input.
[[nodiscard]] terrain_window_input_result
prepare_terrain_window(const map_effective_view& view, std::span<const paint_region_set> paint,
                       const scene_acquisition_limits& limits = {},
                       std::pmr::memory_resource& memory = *std::pmr::get_default_resource()) noexcept;

[[nodiscard]] terrain_window_result
mesh_terrain_window(const terrain_window_input& input,
                    std::pmr::memory_resource& memory = *std::pmr::get_default_resource()) noexcept;

} // namespace khaoz::worlddata::map
