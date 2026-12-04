#pragma once

#include "buffer.hpp"

namespace khaoz::metal {

inline constexpr uint32_t color_attachment_limit = 8;
inline constexpr uint32_t texture_extent_limit = 16384;

struct image_format {
    MTL::PixelFormat metal;
    uint32_t texel_bytes;
    bool depth;
    bool stencil{};
};

image_format pixel_format(khaoz_gpu_pixel_format format, bool depth_usage = false);
uint32_t mip_extent(uint32_t size, uint32_t level) noexcept;

struct texture {
    texture(MTL::Device& adapter, const khaoz_gpu_texture_desc& request);

    const khaoz_gpu_texture_desc desc;
    const image_format format;
    uint32_t row_pitch{};
    NS::SharedPtr<MTL::Texture> image;
    std::shared_ptr<buffer> readback;
};

struct sampler {
    NS::SharedPtr<MTL::SamplerState> state;
};

std::shared_ptr<sampler> make_sampler(MTL::Device& adapter, const khaoz_gpu_sampler_desc& request);
std::shared_ptr<texture> texture_for(khaoz_gpu_handle owner, khaoz_gpu_handle id);

} // namespace khaoz::metal
