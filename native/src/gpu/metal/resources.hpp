#pragma once

#include "image.hpp"

#include <span>
#include <variant>
#include <vector>

namespace khaoz::metal {

struct resource_layout {
    std::vector<khaoz_gpu_resource_layout_element> elements;
    bool has_dynamic{};

    bool matches(const resource_layout& other) const noexcept;
};

using resource_object = std::variant<std::shared_ptr<buffer>, std::shared_ptr<texture>, std::shared_ptr<sampler>>;

struct bound_resource {
    khaoz_gpu_resource_binding window;
    resource_object object;
};

struct resource_set {
    std::shared_ptr<const resource_layout> layout;
    std::vector<bound_resource> bindings;
};

struct set_binding {
    std::shared_ptr<const resource_set> set;
    uint32_t offset{};
};

struct argument_slot {
    uint32_t set;
    uint32_t binding;
    uint32_t index;
};

struct stage_arguments {
    std::vector<argument_slot> buffers;
    std::vector<argument_slot> textures;
    std::vector<argument_slot> samplers;
};

struct graphics_arguments {
    std::array<stage_arguments, 2> stages;
};

inline constexpr uint32_t buffer_argument_limit = 31;
inline constexpr uint32_t set_limit = 16;

std::shared_ptr<const resource_layout> layout_for(khaoz_gpu_handle owner, khaoz_gpu_handle id);
std::shared_ptr<const resource_set> set_for(khaoz_gpu_handle owner, khaoz_gpu_handle id);
void require_layout_shape(std::span<const khaoz_gpu_shader_binding_v2> reflection,
                          std::span<const std::shared_ptr<const resource_layout>> layouts);
void require_binding_visibility(const khaoz_gpu_shader_binding_v2& binding, uint32_t declared_stages);
graphics_arguments plan_arguments(std::span<const khaoz_gpu_shader_binding_v2> reflection,
                                  std::span<const std::shared_ptr<const resource_layout>> layouts,
                                  uint32_t vertex_count);
stage_arguments plan_compute_arguments(std::span<const khaoz_gpu_shader_binding_v2> reflection,
                                       std::span<const std::shared_ptr<const resource_layout>> layouts);

struct uniform_segment {
    uint32_t index;
    uint32_t alignment;
};

void require_dynamic_element(const set_binding& binding, uint32_t slot);
void validate_buffer_argument(const set_binding& binding, argument_slot slot, uniform_segment segment);
void validate_dynamic_binding(const set_binding& binding, uint32_t slot, uniform_segment segment);

} // namespace khaoz::metal
