#pragma once

#include "paint_sources.hpp"

namespace khaoz::worlddata::map::paint {

struct target_cells {
    const space_patch_read* read;
    cell_mask cells;
};

struct target_face {
    patch_key_view key;
    ground_face face;
    surface_triangle triangle;
    polygon parent;
    bounds box;
};

using face_pair = std::pair<std::size_t, std::size_t>;

exact_value enclosing_bound(arithmetic& math, const wide_rational& value, bool ceiling);

std::optional<std::pmr::vector<target_cells>>
find_target_cells(arithmetic& math, const effective_surface& target, std::span<const source> paints,
                  std::span<const space_patch_read> reads, std::int64_t allowance, std::pmr::memory_resource& memory);
std::pmr::vector<target_face> capture_targets(const fp::FpScope& scope, const effective_surface& target,
                                              std::span<const target_cells> cells, arithmetic& math,
                                              preparation_bytes& bytes, std::pmr::memory_resource& memory);
std::optional<std::pmr::vector<face_pair>> candidate_pairs(arithmetic& math, std::span<const target_face> faces,
                                                           std::span<const source> sources, std::int64_t limit,
                                                           preparation_bytes& bytes, std::pmr::memory_resource& memory);

} // namespace khaoz::worlddata::map::paint
