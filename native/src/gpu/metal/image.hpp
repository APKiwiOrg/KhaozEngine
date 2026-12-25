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

[[noreturn]] void refuse_texture_format(const khaoz_gpu_texture_desc& desc, khaoz_gpu_handle id = 0);
image_format pixel_format(uint32_t format, bool depth_usage = false);
uint32_t mip_extent(uint32_t size, uint32_t level) noexcept;
bool valid_sample_count(MTL::Device& adapter, uint32_t count);
uint32_t sample_count_mask(MTL::Device& adapter);

struct image_plane {
    uint32_t mip;
    uint32_t layer;
};

struct staging_layout {
    uint64_t offset;
    uint64_t row_pitch;
    uint64_t size;
};

struct texture {
    texture(MTL::Device& adapter, const khaoz_gpu_texture_desc& request);
    texture(const khaoz_gpu_texture_desc& request, NS::SharedPtr<MTL::Texture> borrowed)
        : desc(request), format(pixel_format(desc.format)), image(std::move(borrowed)) {}

    const khaoz_gpu_texture_desc desc;
    const image_format format;
    uint32_t slices() const noexcept;
    uint32_t staging_texel_bytes() const noexcept;
    staging_layout layout(image_plane plane) const noexcept;
    NS::SharedPtr<MTL::Texture> image;
    std::shared_ptr<buffer> readback;
    gpu::memory_lease memory;
};

struct sampler {
    NS::SharedPtr<MTL::SamplerState> state;
};

std::shared_ptr<sampler> make_sampler(MTL::Device& adapter, const khaoz_gpu_sampler_desc& request);
std::shared_ptr<texture> texture_for(khaoz_gpu_handle owner, khaoz_gpu_handle id);

} // namespace khaoz::metal
