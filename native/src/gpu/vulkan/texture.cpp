#include "texture.hpp"
#include "device.hpp"
#include "pixel_format.hpp"

#include <algorithm>
#include <bit>
#include <limits>

namespace khaoz::vulkan {
namespace {

using namespace khaoz::gpu;

[[noreturn]] void refuse_texture_format_usage(const khaoz_gpu_texture_desc& request) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(KHAOZ_GPU_REASON_TEXTURE_FORMAT_USAGE);
    details.invalid_value = request.format;
    details.required_usage = request.usage;
    throw refusal_error{KHAOZ_ERROR_UNSUPPORTED, details, "The adapter does not support this texture format and usage"};
}

bool cube_geometry(const khaoz_gpu_texture_desc& request) {
    return request.width == request.height && request.array_layers <= std::numeric_limits<uint32_t>::max() / 6;
}

// A cube with unusable geometry keeps its declared layers until the constructor refuses it in order.
uint32_t layer_count(const khaoz_gpu_texture_desc& request) {
    if (request.width == 0 || request.height == 0 || request.array_layers == 0 || request.mip_levels == 0 ||
        request.is_array > 1) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The texture shape exceeds the supported limits");
    }

    const bool cube = (request.usage & abi_u32(KHAOZ_GPU_TEXTURE_CUBEMAP)) != 0;
    return cube && cube_geometry(request) ? request.array_layers * 6 : request.array_layers;
}

uint32_t checked_size(uint64_t bytes) {
    if (bytes > std::numeric_limits<uint32_t>::max())
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE,
               "The staging texture exceeds its 32-bit byte range");
    return static_cast<uint32_t>(bytes);
}

} // namespace

texture::texture(const device& owner, const khaoz_gpu_texture_desc& request)
    : desc(request), layers(layer_count(request)), owner_(owner) {
    constexpr auto staging_usage = abi_u32(KHAOZ_GPU_TEXTURE_STAGING);
    constexpr auto sampled_usage = abi_u32(KHAOZ_GPU_TEXTURE_SAMPLED);
    constexpr auto cube_usage = abi_u32(KHAOZ_GPU_TEXTURE_CUBEMAP);
    constexpr auto target_usage = abi_u32(KHAOZ_GPU_TEXTURE_RENDER_TARGET);
    constexpr auto depth_usage = abi_u32(KHAOZ_GPU_TEXTURE_DEPTH_STENCIL);
    constexpr auto mip_usage = abi_u32(KHAOZ_GPU_TEXTURE_GENERATE_MIPMAPS);
    constexpr auto storage_usage = abi_u32(KHAOZ_GPU_TEXTURE_STORAGE);
    constexpr auto supported = sampled_usage | cube_usage | target_usage | depth_usage | mip_usage | storage_usage;
    const bool cube = (desc.usage & cube_usage) != 0;
    const bool color = (desc.usage & target_usage) != 0;
    const bool depth = (desc.usage & depth_usage) != 0;
    const bool storage = (desc.usage & storage_usage) != 0;
    const bool attachment = color || depth;
    const bool staging_only = desc.usage == staging_usage;
    const bool sampled = sampled_texture(desc.usage);
    const bool sampled_cube_array = sampled && cube && desc.array_layers > 1;
    const bool multisampled = desc.sample_count != 1;
    if (multisampled && (desc.array_layers > 1 || desc.is_array != 0)) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE,
               "Multisampled textures require a single non-array layer");
    }
    const bool invalid_samples = !std::has_single_bit(desc.sample_count) || desc.sample_count > 32 ||
                                 (multisampled && !staging_only && (desc.mip_levels != 1 || cube || storage));
    if (!staging_only && (desc.usage & staging_usage) != 0)
        refuse_texture_format_usage(desc);
    const bool use_depth_format = depth || (staging_only && combined_depth_format(desc.format));
    const auto format =
        use_depth_format ? pixel_format{find_depth_format(desc.format), 4} : find_color_format(desc.format);
    if (format.format == VK_FORMAT_UNDEFINED)
        refuse_texture_format_usage(desc);
    if (!staging_only && (desc.usage & ~supported) != 0) {
        khaoz_gpu_refusal details{};
        details.reason = abi_u32(KHAOZ_GPU_REASON_INVALID_ARGUMENT);
        details.invalid_value = desc.usage;
        throw refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The texture usage contains unknown flags"};
    }
    if (cube && !cube_geometry(desc))
        refuse_texture_format_usage(desc);
    if (invalid_samples || (color && depth) || ((depth || multisampled) && (desc.usage & mip_usage) != 0))
        refuse_texture_format_usage(desc);
    if (desc.mip_levels > static_cast<uint32_t>(std::bit_width(std::max(desc.width, desc.height))))
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The mip count exceeds the full chain");
    if ((cube && desc.array_layers > 1 && owner.enabled_features.imageCubeArray == VK_FALSE) ||
        (attachment && !owner.supports_attachment_format(desc)))
        refuse_texture_format_usage(desc);
    texel_bytes_ = format.bytes;
    if (depth)
        aspects = depth_aspects(format.format);

    if (staging_only) {
        uint64_t layer_pitch = 0;
        planes_.reserve(desc.mip_levels);
        for (uint32_t mip = 0; mip < desc.mip_levels; ++mip) {
            const auto mip_extent = extent(mip);
            const auto row = checked_size(uint64_t{mip_extent.width} * texel_bytes_);
            const auto size = checked_size(uint64_t{row} * mip_extent.height);
            planes_.push_back({checked_size(layer_pitch), row, size});
            layer_pitch += (uint64_t{size} + 3u) & ~uint64_t{3};
        }
        layer_pitch_ = checked_size(layer_pitch);
        auto single_sample = desc;
        single_sample.sample_count = 1;
        staging = std::make_shared<buffer>(
            owner.allocator, owner.memory(),
            buffer_allocation{.size = checked_size(layer_pitch * layers),
                              .usage = abi_u32(KHAOZ_GPU_BUFFER_STAGING),
                              .upload = false,
                              .texture_payload = texel_payload(single_sample, layers, texel_bytes_)});
        return;
    }

    const bool can_blit =
        !depth && !multisampled &&
        std::max(desc.width, desc.height) <= static_cast<uint32_t>(std::numeric_limits<int32_t>::max()) &&
        owner.supports_linear_blit(format.format);
    mip_generation_ = desc.mip_levels > 1 && can_blit;
    if ((desc.usage & mip_usage) != 0 && !can_blit)
        refuse_texture_format_usage(desc);
    if ((desc.usage & sampled_usage) != 0)
        resting = VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
    else if (storage)
        resting = VK_IMAGE_LAYOUT_GENERAL;
    else if (depth)
        resting = VK_IMAGE_LAYOUT_DEPTH_STENCIL_ATTACHMENT_OPTIMAL;
    else if (color)
        resting = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL;
    const VkImageCreateInfo image{
        .sType = VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO,
        .pNext = nullptr,
        .flags = cube ? static_cast<VkImageCreateFlags>(VK_IMAGE_CREATE_CUBE_COMPATIBLE_BIT) : VkImageCreateFlags{0},
        .imageType = VK_IMAGE_TYPE_2D,
        .format = format.format,
        .extent = {desc.width, desc.height, 1},
        .mipLevels = desc.mip_levels,
        .arrayLayers = layers,
        .samples = static_cast<VkSampleCountFlagBits>(desc.sample_count),
        .tiling = VK_IMAGE_TILING_OPTIMAL,
        .usage = texture_image_usage(desc.usage),
        .sharingMode = VK_SHARING_MODE_EXCLUSIVE,
        .queueFamilyIndexCount = 0,
        .pQueueFamilyIndices = nullptr,
        .initialLayout = VK_IMAGE_LAYOUT_UNDEFINED,
    };
    if (!owner.supports_texture_image(image))
        refuse_texture_format_usage(desc);
    VmaAllocationCreateInfo request_memory{};
    request_memory.usage = VMA_MEMORY_USAGE_AUTO_PREFER_DEVICE;
    const auto payload = texel_payload(desc, layers, texel_bytes_);
    const bool own_memory = payload >= (attachment || storage ? own_target_memory_bytes : own_memory_bytes);
    check(create_with_memory(request_memory, own_memory,
                             [&](const VmaAllocationCreateInfo& memory) {
                                 return vmaCreateImage(owner.allocator, &image, &memory, &handle, &allocation_,
                                                       nullptr);
                             }),
          {"vmaCreateImage", "Could not allocate a texture"});

    try {
        auto view = info<VkImageViewCreateInfo>(VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO);
        view.image = handle;
        view.format = format.format;
        const auto planar_view = desc.is_array != 0 || layers > 1 ? VK_IMAGE_VIEW_TYPE_2D_ARRAY : VK_IMAGE_VIEW_TYPE_2D;
        const auto create_view = [&](VkImageView& result, const char* failure) {
            create_handle(result,
                          [&](auto* out) { return owner.api.vkCreateImageView(owner.handle, &view, nullptr, out); },
                          {"vkCreateImageView", failure});
        };
        if (sampled) {
            const auto cube_view = sampled_cube_array ? VK_IMAGE_VIEW_TYPE_CUBE_ARRAY : VK_IMAGE_VIEW_TYPE_CUBE;
            view.viewType = cube ? cube_view : planar_view;
            const auto sampled_aspect = depth ? abi_u32(VK_IMAGE_ASPECT_DEPTH_BIT) : aspects;
            view.subresourceRange = {sampled_aspect, 0, desc.mip_levels, 0, layers};
            create_view(sampled_view, "Could not create the sampled texture view");
        }
        if (storage) {
            view.viewType = planar_view;
            view.subresourceRange = {aspects, 0, 1, 0, layers};
            create_view(storage_view, "Could not create the storage texture view");
        }
        if (attachment) {
            view.viewType = VK_IMAGE_VIEW_TYPE_2D;
            view.subresourceRange = {aspects, 0, 1, 0, 1};
            create_view(attachment_view, "Could not create the attachment view");
        }
    } catch (...) {
        if (storage_view != VK_NULL_HANDLE)
            owner.api.vkDestroyImageView(owner.handle, storage_view, nullptr);
        if (sampled_view != VK_NULL_HANDLE)
            owner.api.vkDestroyImageView(owner.handle, sampled_view, nullptr);
        vmaDestroyImage(owner.allocator, handle, allocation_);
        throw;
    }
    memory_ = {owner.memory(), {.textures = payload}};
}

texture::~texture() {
    if (storage_view != VK_NULL_HANDLE)
        owner_.api.vkDestroyImageView(owner_.handle, storage_view, nullptr);
    if (attachment_view != VK_NULL_HANDLE)
        owner_.api.vkDestroyImageView(owner_.handle, attachment_view, nullptr);
    if (sampled_view != VK_NULL_HANDLE)
        owner_.api.vkDestroyImageView(owner_.handle, sampled_view, nullptr);
    if (handle != VK_NULL_HANDLE)
        vmaDestroyImage(owner_.allocator, handle, allocation_);
}

VkExtent2D texture::extent(uint32_t mip) const {
    return {std::max(1u, desc.width >> mip), std::max(1u, desc.height >> mip)};
}

texture_layout texture::layout(texture_plane plane) const {
    auto result = planes_.at(plane.mip);
    result.offset += layer_pitch_ * plane.layer;
    return result;
}

VkImageSubresourceLayers texture::subresource(texture_plane plane, uint32_t count) const {
    const auto aspect = is_depth() ? VK_IMAGE_ASPECT_DEPTH_BIT : VK_IMAGE_ASPECT_COLOR_BIT;
    return {abi_u32(aspect), plane.mip, plane.layer, count};
}

VkImageSubresourceRange texture::subresource_range(texture_plane plane, uint32_t count) const {
    return {aspects, plane.mip, 1, plane.layer, count};
}

void texture::require_plane(texture_plane plane, khaoz_gpu_handle id) const {
    if (plane.mip >= desc.mip_levels || plane.layer >= layers)
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The selected texture subresource does not exist",
               id);
}

void texture::require_region(texture_plane plane, VkOffset2D offset, VkExtent2D size, khaoz_gpu_handle id) const {
    require_plane(plane, id);
    const auto mip_extent = extent(plane.mip);
    const auto x = static_cast<uint32_t>(offset.x);
    const auto y = static_cast<uint32_t>(offset.y);
    if (size.width == 0 || size.height == 0 || x > mip_extent.width || y > mip_extent.height ||
        size.width > mip_extent.width - x || size.height > mip_extent.height - y) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The region exceeds the texture subresource", id);
    }
}

} // namespace khaoz::vulkan
