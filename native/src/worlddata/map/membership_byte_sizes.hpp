#pragma once

#include <cstddef>

namespace khaoz::worlddata::map::membership_byte_sizes {

inline constexpr std::size_t rank = 8;
inline constexpr std::size_t id = 16;
inline constexpr std::size_t patch_key = 32;
inline constexpr std::size_t record_reference = 48;
inline constexpr std::size_t indexed_record = 40;
inline constexpr std::size_t space = 40;
inline constexpr std::size_t membership_part = 184;
inline constexpr std::size_t membership_flag = 1;
inline constexpr std::size_t point_cut_space = 144;
inline constexpr std::size_t patch_descriptor = 64;
inline constexpr std::size_t cell_mask = 512;
inline constexpr std::size_t patch_demand = 528;
inline constexpr std::size_t bound_demand = 56;
inline constexpr std::size_t cell_demand = 16;
inline constexpr std::size_t patch_product = 656;
inline constexpr std::size_t cell_product = 288;
inline constexpr std::size_t legacy_chart = 56;
inline constexpr std::size_t cell_index_root = 24;
inline constexpr std::size_t cell_index_node = 88;
inline constexpr std::size_t triangle = 328;
inline constexpr std::size_t footprint = 296;
inline constexpr std::size_t portal = 104;
inline constexpr std::size_t prism = 88;
inline constexpr std::size_t ring = 176;
inline constexpr std::size_t polygon_edge = 88;
inline constexpr std::size_t portal_segment = 288;
inline constexpr std::size_t band = 24;
inline constexpr std::size_t band_entry = 64;
inline constexpr std::size_t opening = 64;
inline constexpr std::size_t opening_demand = 528;
inline constexpr std::size_t bound = 96;
inline constexpr std::size_t cell_polygon = 128;
inline constexpr std::size_t exact_value = 16;
inline constexpr std::size_t exact_xz = 32;
inline constexpr std::size_t exact_rectangle = 64;
inline constexpr std::size_t ring_node = 16;
inline constexpr std::size_t ring_place = 16;
inline constexpr std::size_t ring_span = 24;
inline constexpr std::size_t ring_live_edge = 24;
inline constexpr std::size_t exact_point = 48;
inline constexpr std::size_t float3 = 12;
inline constexpr std::size_t lattice_address = 24;
inline constexpr std::size_t ground_face = 32;
inline constexpr std::size_t fallback_cell = 20;
inline constexpr std::size_t paint_coverage = 6;
inline constexpr std::size_t face_offset = 4;
inline constexpr std::size_t tree_links = 32;
inline constexpr std::size_t shared_control = 32;
inline constexpr std::size_t ground_boundary_point = 104;
inline constexpr std::size_t roof_state = 520;

inline constexpr std::size_t roof_group = 32;
inline constexpr std::size_t roof_row = 24;
inline constexpr std::size_t roof_link = 24;
inline constexpr std::size_t room_edge = 24;
inline constexpr std::size_t group_edge = 16;

#if defined(_MSC_VER) && _ITERATOR_DEBUG_LEVEL != 0
// MSVC iterator debugging adds bookkeeping to containers.
inline constexpr bool release_container_layout = false;
#else
inline constexpr bool release_container_layout = true;
#endif

static_assert(sizeof(std::size_t) <= rank);
static_assert(sizeof(void*) <= rank);

} // namespace khaoz::worlddata::map::membership_byte_sizes
