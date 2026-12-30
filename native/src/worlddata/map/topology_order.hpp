#pragma once

#include "surface_records.hpp"

namespace khaoz::worlddata::map::patch_wire {

int pair_order(const vertex_pair& a, const vertex_pair& b) noexcept;
int ref_order(const record_ref& a, const record_ref& b) noexcept;
int boundary_order(const boundary_ref& a, const boundary_ref& b) noexcept;

} // namespace khaoz::worlddata::map::patch_wire
