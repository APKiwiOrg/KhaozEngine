#pragma once

#include "membership_byte_sizes.hpp"

#include <cstddef>

namespace khaoz::worlddata::map::terrain_byte_sizes {

inline constexpr std::size_t reference = 8;
inline constexpr std::size_t receipt = 2U * membership_byte_sizes::shared_control;
inline constexpr std::size_t vector = 32;
inline constexpr std::size_t tree_links = 32;
inline constexpr std::size_t canonical = 280;
inline constexpr std::size_t record_lookup = 56;
inline constexpr std::size_t wall_face = 32;
inline constexpr std::size_t wall_record = 24;
inline constexpr std::size_t published_region = 88;
inline constexpr std::size_t partition = 64;
inline constexpr std::size_t coverage = 72;
inline constexpr std::size_t coverage_view = 96;
inline constexpr std::size_t limb = 8;
inline constexpr std::size_t wide_xz = 80;
inline constexpr std::size_t polygon = 32;
inline constexpr std::size_t sheet = 56;
inline constexpr std::size_t supporting_line = 168;
inline constexpr std::size_t sheet_interval = 40;
inline constexpr std::size_t active_interval = 32;
inline constexpr std::size_t seam_vertex = membership_byte_sizes::lattice_address + membership_byte_sizes::exact_point;
inline constexpr std::size_t seam_address = membership_byte_sizes::lattice_address;
inline constexpr std::size_t feather_event = 56;
inline constexpr std::size_t outline_edge = 64;
inline constexpr std::size_t outline_binding = 72;
inline constexpr std::size_t feather_cell = 24;
inline constexpr std::size_t mesh_vertex = 28;
inline constexpr std::size_t mesh_index = 4;
inline constexpr std::size_t mesh_provenance = 80;
inline constexpr std::size_t mesh_input = 104;
inline constexpr std::size_t part = 224;

} // namespace khaoz::worlddata::map::terrain_byte_sizes
