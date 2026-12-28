#pragma once

#include "accessor_layout.hpp"
#include "accessor_scans.hpp"
#include "tables.hpp"

#include <cstdint>
#include <optional>
#include <span>

namespace khaoz::render::gltf {

struct primitive_context {
    std::span<const checked_accessor> accessors;
    std::span<const checked_view> views;
    bool quantized = false;
};

// The attributes and indices of one primitive. max_joints is the joint count of the largest skin that uses its
// mesh, and nothing when no skin does.
void check_primitive(const primitive_row& primitive, const primitive_context& context,
                     std::optional<std::uint64_t> max_joints, accessor_scans& scans, subject at,
                     std::optional<refusal>& undrawn);

} // namespace khaoz::render::gltf
