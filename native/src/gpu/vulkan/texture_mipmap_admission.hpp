#pragma once

#include "dispatch.hpp"
#include "texture.hpp"

namespace khaoz::vulkan {

struct mipmap_recording {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle commands;
    khaoz_gpu_handle texture;
};

template <class AcquireGate>
void record_mipmaps(device& owner, std::unique_lock<std::mutex>& lock, mipmap_recording request,
                    AcquireGate acquire_gate) {
    {
        const auto target = gpu::registry().get<texture>(request.owner, request.texture, KHAOZ_GPU_KIND_TEXTURE);
        if (target->desc.mip_levels <= 1 || target->handle == VK_NULL_HANDLE) {
            khaoz_gpu_refusal details{};
            details.reason = gpu::abi_u32(KHAOZ_GPU_REASON_MIP_CHAIN_REQUIRED);
            details.subject = request.texture;
            details.invalid_value = target->desc.mip_levels;
            details.required_usage = target->staging != nullptr ? gpu::abi_u32(KHAOZ_GPU_TEXTURE_STAGING) : 0u;
            details.binding = target->handle == VK_NULL_HANDLE ? 1u : 0u;
            throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details,
                                     "Mip generation requires an image with more than one mip level"};
        }
    }
    const auto serial = acquire_gate();
    auto work = require_recording(request.owner, request.commands);
    auto target = gpu::registry().get<texture>(request.owner, request.texture, KHAOZ_GPU_KIND_TEXTURE);
    if (!target->can_generate_mipmaps()) {
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED,
                    "Mip generation requires a single-sample color texture with linear blit support", request.texture);
    }
    owner.while_unlocked(lock, [&] {
        const auto active = std::move(work);
        const auto image = std::move(target);
        active->generate_mipmaps(image);
    });
}

} // namespace khaoz::vulkan
