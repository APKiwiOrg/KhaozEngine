#include "sampler.hpp"
#include "dispatch.hpp"

#include <algorithm>
#include <cmath>

namespace khaoz::vulkan {
namespace {

using namespace khaoz::gpu;

VkSamplerAddressMode address(uint32_t mode) {
    switch (mode) {
    case abi_u32(KHAOZ_GPU_ADDRESS_WRAP):
        return VK_SAMPLER_ADDRESS_MODE_REPEAT;
    case abi_u32(KHAOZ_GPU_ADDRESS_MIRROR):
        return VK_SAMPLER_ADDRESS_MODE_MIRRORED_REPEAT;
    case abi_u32(KHAOZ_GPU_ADDRESS_CLAMP):
        return VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE;
    case abi_u32(KHAOZ_GPU_ADDRESS_BORDER):
        return VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_BORDER;
    default:
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "The sampler address mode is invalid");
    }
}

} // namespace

sampler::sampler(const device& owner, const khaoz_gpu_sampler_desc& request) : owner_(owner) {
    if (request.filter > gpu::abi_u32(KHAOZ_GPU_FILTER_ANISOTROPIC)) {
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "The sampler filter is invalid");
    }
    const auto& limits = owner.physical.properties.limits;
    const auto bias = owner.sampler_lod_bias ? static_cast<float>(request.mip_lod_bias) : 0.0f;
    if (std::abs(bias) > limits.maxSamplerLodBias) {
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE,
                    "The sampler LOD bias exceeds the device limit");
    }
    const bool point = request.filter == gpu::abi_u32(KHAOZ_GPU_FILTER_POINT);
    const bool anisotropy = owner.sampler_anisotropy && request.filter == gpu::abi_u32(KHAOZ_GPU_FILTER_ANISOTROPIC);
    auto create = info<VkSamplerCreateInfo>(VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO);
    create.minFilter = create.magFilter = point ? VK_FILTER_NEAREST : VK_FILTER_LINEAR;
    create.mipmapMode = point ? VK_SAMPLER_MIPMAP_MODE_NEAREST : VK_SAMPLER_MIPMAP_MODE_LINEAR;
    create.addressModeU = address(request.address_u);
    create.addressModeV = address(request.address_v);
    create.addressModeW = address(request.address_w);
    create.maxLod = VK_LOD_CLAMP_NONE;
    create.borderColor = VK_BORDER_COLOR_FLOAT_TRANSPARENT_BLACK;
    create.mipLodBias = bias;
    create.anisotropyEnable = anisotropy;
    create.maxAnisotropy = std::clamp(static_cast<float>(request.max_anisotropy), 1.0f, limits.maxSamplerAnisotropy);
    create_handle(
        handle, [&](auto* out) { return owner.api.vkCreateSampler(owner.handle, &create, nullptr, out); },
        "Could not create the sampler");
}

sampler::~sampler() { owner_.api.vkDestroySampler(owner_.handle, handle, nullptr); }

} // namespace khaoz::vulkan

khaoz_status KHAOZ_CALL khaoz_gpu_sampler_create(khaoz_gpu_handle owner, const khaoz_gpu_sampler_desc* desc,
                                                 khaoz_gpu_handle* id, khaoz_gpu_refusal* refusal) {
    using namespace khaoz;
    return vulkan::with_device(owner, refusal, [&](auto& device, auto&) {
        gpu::output(id) = 0;
        const auto& request = gpu::descriptor(desc);
        *id = gpu::registry().add(owner, KHAOZ_GPU_KIND_SAMPLER, std::make_shared<vulkan::sampler>(device, request));
    });
}
