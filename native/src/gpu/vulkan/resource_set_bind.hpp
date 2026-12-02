#pragma once

#include "gpu/abi.hpp"
#include "gpu/backend_device.hpp"
#include "graphics_draw_state.hpp"
#include "resource_set.hpp"

namespace khaoz::vulkan {

inline void require_set_bind(const resource_set* set, const gpu::resource_set_binding& binding) {
    using namespace gpu;
    const auto slot = binding.slot;
    const auto dynamic_offset = binding.dynamic_offset;
    const auto dynamic_count = set == nullptr ? 0u : set->layout->dynamic_uniform_count();
    if (dynamic_offset != 0 && dynamic_count > 1)
        refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "A set supports one dynamic uniform");
    if (set != nullptr && dynamic_offset != 0 && dynamic_count == 0) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_DRAW_DYNAMIC_ELEMENT);
        details.binding = slot;
        details.invalid_value = dynamic_offset;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The set declares no dynamic offset"};
    }
    if (slot >= graphics_draw_state::set_slots) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_DRAW_SET_SLOT);
        details.invalid_value = slot;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The resource set slot is out of range"};
    }
}
} // namespace khaoz::vulkan
