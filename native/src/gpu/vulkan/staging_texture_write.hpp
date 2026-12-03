#pragma once

#include "dispatch.hpp"

#include <cstring>
#include <type_traits>

namespace khaoz::vulkan {

struct staging_texture_write {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle texture;
    const void* source;
    uint64_t offset;
    uint32_t pitch;
    uint32_t row_bytes;
    uint32_t rows;
};

template <class AfterDriver = decltype([]() noexcept {})>
    requires std::is_nothrow_invocable_v<AfterDriver&>
void write_staging_texture(device& owner, std::unique_lock<std::mutex>& lock, std::shared_ptr<buffer> staging,
                           const staging_texture_write& request, AfterDriver after_driver = {}) {
    const auto last_use = staging->last_use;
    constexpr auto write = gpu::abi_u32(KHAOZ_GPU_MAP_WRITE);
    gpu::registry().set_map(request.texture, write);
    staging->reserve_map(write);
    owner.while_unlocked(lock, [&] {
        auto lease = std::move(staging);
        const auto retire = [&] {
            after_driver();
            const std::lock_guard gate(owner.mutex);
            lease->cancel_map();
            gpu::registry().clear_map_if_live(request.texture);
        };
        try {
            if (last_use > owner.poll()) {
                gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_TEXTURE_BUSY,
                            "The texture still has queued GPU accesses", request.texture);
            }
            owner.require_live();
            gpu::registry().inspect(request.owner, request.texture, KHAOZ_GPU_KIND_TEXTURE);
            auto* destination = static_cast<uint8_t*>(lease->map(write, false)) + request.offset;
            const auto* source = static_cast<const uint8_t*>(request.source);
            for (uint32_t row = 0; row < request.rows; ++row) {
                std::memcpy(destination + uint64_t{row} * request.pitch, source + uint64_t{row} * request.row_bytes,
                            request.row_bytes);
            }
            lease->unmap(false);
        } catch (...) {
            retire();
            throw;
        }
        retire();
    });
}

} // namespace khaoz::vulkan
