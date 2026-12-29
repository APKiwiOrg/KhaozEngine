#pragma once

#include "accessor_layout.hpp"
#include "tables.hpp"
#include "work.hpp"

#include <cstdint>
#include <span>

namespace khaoz::render::gltf {

struct checked_content;

// The number of corners to visit, including triangles that may be dropped for repeated indices.
[[nodiscard]] std::uint64_t primitive_corner_bound(const primitive_row& primitive,
                                                   std::span<const checked_accessor> accessors) noexcept;

[[nodiscard]] std::uint32_t budget_geometry(const document_tables& tables, const checked_content& content,
                                            work_count& work, std::uint32_t copies = 1);

} // namespace khaoz::render::gltf
