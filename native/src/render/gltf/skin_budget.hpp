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
struct clip_key_budget {
    std::uint32_t vector_keys = 0;
    std::uint32_t quaternion_keys = 0;
};

[[nodiscard]] std::uint32_t sampler_key_count(const animation_sampler_row& sampler,
                                              std::span<const checked_accessor> accessors) noexcept;

void budget_animation_keys(const document_tables& tables, std::span<const checked_accessor> accessors, work_count& work,
                           std::span<clip_key_budget> clips = {});

} // namespace khaoz::render::gltf
