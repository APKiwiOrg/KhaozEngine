#pragma once

#include "memory.hpp"

#include <memory>

namespace khaoz::vulkan {

class device;

struct texture_plane {
    uint32_t mip;
    uint32_t layer;
};

struct texture_layout {
    uint32_t offset;
    uint32_t row_pitch;
    uint32_t size;
};

class texture {
  public:
    texture(const device& owner, const khaoz_gpu_texture_desc& request);
    ~texture();
    texture(const texture&) = delete;
    texture& operator=(const texture&) = delete;

    uint32_t texel_bytes() const noexcept { return texel_bytes_; }
    bool can_generate_mipmaps() const noexcept { return mip_generation_; }
    VkExtent2D extent(uint32_t mip) const;
    texture_layout layout(texture_plane plane) const;
    VkImageSubresourceLayers subresource(texture_plane plane, uint32_t count = 1) const;
    VkImageSubresourceRange subresource_range(texture_plane plane, uint32_t count = 1) const;
    bool is_depth() const noexcept { return (aspects & gpu::abi_u32(VK_IMAGE_ASPECT_DEPTH_BIT)) != 0; }
    void require_plane(texture_plane plane, khaoz_gpu_handle id) const;
    void require_region(texture_plane plane, VkOffset2D offset, VkExtent2D size, khaoz_gpu_handle id) const;

    const khaoz_gpu_texture_desc desc;
    const uint32_t layers;
    VkImage handle{};
    VkImageView sampled_view{};
    VkImageView storage_view{};
    VkImageView attachment_view{};
    VkImageView storage_view{};
    VkImageAspectFlags aspects{gpu::abi_u32(VK_IMAGE_ASPECT_COLOR_BIT)};
    VkImageLayout resting{VK_IMAGE_LAYOUT_GENERAL};
    std::shared_ptr<buffer> staging;

  private:
    const device& owner_;
    VmaAllocation allocation_{};
    uint32_t texel_bytes_{};
    bool mip_generation_{};
    uint32_t layer_pitch_{};
    std::vector<texture_layout> planes_;
};

} // namespace khaoz::vulkan
