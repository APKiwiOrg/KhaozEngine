#pragma once

#include "accessor_layout.hpp"
#include "tables.hpp"
#include "work.hpp"

#include <cstdint>
#include <optional>
#include <span>

namespace khaoz::render::gltf {

struct skin_attributes {
    accessor_index position;
    accessor_index joints;
    accessor_index weights;
};

[[nodiscard]] std::optional<skin_attributes> skin_attributes_of(const primitive_row& primitive) noexcept;
[[nodiscard]] bool is_pose_channel(const channel_row& channel) noexcept;

struct skin_budget {
    std::uint32_t vertices;
    std::uint32_t corners;
};

[[nodiscard]] skin_budget budget_skin(const document_tables& tables, std::span<const checked_accessor> accessors,
                                      work_count& work, bool read_vertices);
void budget_animation_keys(const document_tables& tables, std::span<const checked_accessor> accessors,
                           work_count& work);

} // namespace khaoz::render::gltf
