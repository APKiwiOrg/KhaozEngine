#pragma once

#include "khaoz/khaoz_gpu.h"

namespace khaoz::gpu {

struct texture_sampling_extent {
    static constexpr uint32_t side_mask = 0x7fffu;
    static constexpr uint32_t normalized_bit = 1u << 30u;

    uint32_t packed{};

    static texture_sampling_extent from(const khaoz_gpu_texture_desc& desc) noexcept {
        if (desc.width > side_mask || desc.height > side_mask || desc.is_array != 0 || desc.array_layers != 1 ||
            desc.sample_count != 1 || (desc.usage & KHAOZ_GPU_TEXTURE_CUBEMAP) != 0)
            return {};
        const bool normalized = desc.format == KHAOZ_GPU_FORMAT_RGBA8_UNORM ||
                                desc.format == KHAOZ_GPU_FORMAT_BGRA8_UNORM || desc.format == KHAOZ_GPU_FORMAT_R8_UNORM;
        return {desc.width | (desc.height << 15u) | (normalized ? normalized_bit : 0u)};
    }

    [[nodiscard]] uint32_t width() const noexcept { return packed & side_mask; }
    [[nodiscard]] uint32_t height() const noexcept { return (packed >> 15u) & side_mask; }
    [[nodiscard]] bool normalized() const noexcept { return (packed & normalized_bit) != 0; }
};

} // namespace khaoz::gpu
