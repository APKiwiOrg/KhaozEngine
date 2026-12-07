#include "abi/abi_guard.hpp"
#include "khaoz/khaoz_render.h"

#include <algorithm>
#include <atomic>
#include <cstring>
#include <limits>
#include <mutex>
#include <vector>

namespace {

khaoz_status refuse(khaoz_render_refusal* refusal, khaoz_status status, khaoz_render_refusal details,
                    const char* diagnostic) noexcept {
    if (refusal != nullptr)
        *refusal = details;
    khaoz::abi::set_last_error(diagnostic);
    return status;
}

uint64_t thread_token() noexcept {
    static std::atomic_uint64_t next{1};
    // An OS thread ID can be reused after the creating thread exits.
    thread_local const auto token = next.fetch_add(1, std::memory_order_relaxed);
    return token;
}

class renderer_registry {
    static constexpr uint64_t tag = 0x5200000000000000ULL;
    static constexpr uint64_t tag_mask = 0xff00000000000000ULL;
    static constexpr uint32_t index_bits = 24;
    static constexpr uint32_t capacity = 1u << index_bits;

    struct slot {
        khaoz_gpu_handle device{};
        uint64_t owner_thread{};
        uint32_t generation{};
        uint32_t next_free{capacity};
    };

  public:
    khaoz_status create(khaoz_gpu_handle device, khaoz_renderer_token& renderer, khaoz_render_refusal* refusal) {
        std::lock_guard lock(mutex_);
        if (std::ranges::any_of(slots_, [device](const slot& entry) { return entry.device == device; })) {
            return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT,
                          {.reason = KHAOZ_RENDER_REASON_DEVICE_IN_USE, .device = device},
                          "The GPU device already has a renderer");
        }
        auto index = free_;
        if (index == capacity) {
            if (slots_.size() == capacity) {
                return refuse(refusal, KHAOZ_ERROR_OUT_OF_MEMORY, {}, "The renderer token namespace is exhausted");
            }
            index = static_cast<uint32_t>(slots_.size());
            slots_.emplace_back();
        } else {
            free_ = slots_[index].next_free;
        }
        auto& entry = slots_[index];
        entry.device = device;
        entry.owner_thread = thread_token();
        renderer = tag | (uint64_t{++entry.generation} << index_bits) | index;
        return KHAOZ_OK;
    }

    khaoz_status destroy(khaoz_renderer_token renderer, khaoz_render_refusal* refusal) {
        if (renderer != 0 && (renderer & tag_mask) != tag) {
            return refuse(refusal, KHAOZ_ERROR_WRONG_KIND,
                          {.reason = KHAOZ_RENDER_REASON_RENDERER_KIND, .renderer = renderer},
                          "The token has the wrong kind for a renderer");
        }

        std::lock_guard lock(mutex_);
        const auto index = static_cast<uint32_t>(renderer & (capacity - 1u));
        const auto generation = static_cast<uint32_t>(renderer >> index_bits);
        if (index >= slots_.size() || slots_[index].device == 0 || slots_[index].generation != generation) {
            return refuse(refusal, KHAOZ_ERROR_STALE_HANDLE,
                          {.reason = KHAOZ_RENDER_REASON_RENDERER_STALE, .renderer = renderer},
                          "The renderer token is invalid or has been released");
        }
        auto& entry = slots_[index];
        if (entry.owner_thread != thread_token()) {
            return refuse(refusal, KHAOZ_ERROR_WRONG_OWNER,
                          {.reason = KHAOZ_RENDER_REASON_WRONG_THREAD, .device = entry.device, .renderer = renderer},
                          "The renderer must be destroyed on its creating thread");
        }

        entry.device = 0;
        if (entry.generation != std::numeric_limits<uint32_t>::max()) {
            entry.next_free = free_;
            free_ = index;
        }
        return KHAOZ_OK;
    }

  private:
    std::mutex mutex_;
    std::vector<slot> slots_;
    uint32_t free_{capacity};
};

renderer_registry& registry() {
    static renderer_registry value;
    return value;
}

khaoz_status validate_device(khaoz_gpu_handle device, khaoz_render_refusal* refusal) {
    khaoz_gpu_device_info_v3 info{};
    info.size = sizeof(info);
    info.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
    khaoz_gpu_refusal gpu_refusal{};
    const auto status = khaoz_gpu_device_describe_v3(device, &info, &gpu_refusal);
    if (status == KHAOZ_OK)
        return KHAOZ_OK;
    if (gpu_refusal.reason == KHAOZ_GPU_REASON_STALE) {
        return refuse(refusal, KHAOZ_ERROR_STALE_HANDLE, {.reason = KHAOZ_RENDER_REASON_DEVICE_STALE, .device = device},
                      "The renderer's GPU device token is invalid or has been released");
    }
    if (gpu_refusal.reason == KHAOZ_GPU_REASON_KIND) {
        return refuse(refusal, KHAOZ_ERROR_WRONG_KIND, {.reason = KHAOZ_RENDER_REASON_DEVICE_KIND, .device = device},
                      "The renderer requires a GPU device token");
    }
    return refuse(refusal, KHAOZ_ERROR_FAULTED, {.reason = KHAOZ_RENDER_REASON_DEVICE_UNAVAILABLE, .device = device},
                  "The renderer's GPU device is unavailable");
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_render_renderer_create(const khaoz_render_renderer_desc* desc,
                                                     khaoz_renderer_token* renderer, khaoz_render_refusal* refusal) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (refusal != nullptr)
            *refusal = {};
        if (renderer == nullptr) {
            return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT, {.reason = KHAOZ_RENDER_REASON_OUTPUT_REQUIRED},
                          "A renderer token output pointer is required");
        }
        *renderer = 0;
        uint32_t size{};
        if (desc != nullptr)
            std::memcpy(&size, desc, sizeof(size));
        if (size != sizeof(khaoz_render_renderer_desc)) {
            return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT,
                          {.reason = KHAOZ_RENDER_REASON_DESCRIPTOR_SIZE, .descriptor_value = size},
                          "Invalid renderer descriptor size");
        }
        if (desc->version != KHAOZ_RENDER_DESCRIPTOR_VERSION) {
            return refuse(refusal, KHAOZ_ERROR_INVALID_ARGUMENT,
                          {.reason = KHAOZ_RENDER_REASON_DESCRIPTOR_VERSION, .descriptor_value = desc->version},
                          "Unsupported renderer descriptor version");
        }
        if (const auto status = validate_device(desc->device, refusal); status != KHAOZ_OK)
            return status;
        return registry().create(desc->device, *renderer, refusal);
    });
}

khaoz_status KHAOZ_CALL khaoz_render_renderer_destroy(khaoz_renderer_token renderer, khaoz_render_refusal* refusal) {
    return khaoz::abi::guard([&] {
        if (refusal != nullptr)
            *refusal = {};
        return registry().destroy(renderer, refusal);
    });
}
