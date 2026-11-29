#pragma once

#include "vulkan/device.hpp"

#include <limits>
#include <mutex>
#include <unordered_map>

namespace khaoz::gpu {

class handles {
  public:
    khaoz_gpu_handle add_device(std::unique_ptr<vulkan::device> device) {
        const auto id = next_handle();
        devices_.emplace(id, std::move(device));
        return id;
    }

    vulkan::device& device(khaoz_gpu_handle id) {
        if (auto entry = devices_.find(id); entry != devices_.end())
            return *entry->second;
        if (auto entry = resources_.find(id); entry != resources_.end())
            wrong_kind(id, KHAOZ_GPU_KIND_DEVICE, entry->second.kind);
        stale(id);
    }

    void remove_device(khaoz_gpu_handle id) {
        device(id).close();
        std::erase_if(resources_, [id](const auto& entry) { return entry.second.owner == id; });
        const uint32_t validation_errors = device(id).release();
        devices_.erase(id);
        if (validation_errors != 0) {
            refuse(KHAOZ_ERROR_INTERNAL, KHAOZ_GPU_REASON_VALIDATION, "Validation reported GPU errors", id);
        }
    }

    template <class T> khaoz_gpu_handle add(khaoz_gpu_handle owner, khaoz_gpu_kind kind, std::shared_ptr<T> value) {
        const auto id = next_handle();
        resources_.emplace(id, resource{owner, kind, std::move(value)});
        return id;
    }

    template <class T> std::shared_ptr<T> get(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_kind kind) {
        const auto& entry = require_resource(owner, id);
        if (entry.kind != kind)
            wrong_kind(id, kind, entry.kind);
        return std::static_pointer_cast<T>(entry.value);
    }

    void remove(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
        require_resource(owner, id);
        resources_.erase(id);
    }

    std::mutex mutex;

  private:
    struct resource {
        khaoz_gpu_handle owner;
        khaoz_gpu_kind kind;
        std::shared_ptr<void> value;
    };

    const resource& require_resource(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
        const auto entry = resources_.find(id);
        if (entry == resources_.end()) {
            if (devices_.contains(id))
                wrong_kind(id, static_cast<khaoz_gpu_kind>(0), KHAOZ_GPU_KIND_DEVICE);
            stale(id);
        }
        const auto& item = entry->second;
        if (item.owner != owner) {
            throw refusal_error{KHAOZ_ERROR_WRONG_OWNER,
                                {KHAOZ_GPU_REASON_OWNER, 0, id, owner, item.owner, item.kind, item.kind},
                                "The resource belongs to another device"};
        }
        return item;
    }

    [[noreturn]] static void stale(khaoz_gpu_handle id) {
        refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The GPU handle is invalid or has been released", id);
    }

    [[noreturn]] static void wrong_kind(khaoz_gpu_handle id, khaoz_gpu_kind expected, khaoz_gpu_kind actual) {
        throw refusal_error{KHAOZ_ERROR_WRONG_KIND,
                            {KHAOZ_GPU_REASON_KIND, 0, id, 0, 0, expected, actual},
                            "The GPU handle has the wrong kind"};
    }

    khaoz_gpu_handle next_handle() {
        if (next_ == 0x4800000000000000ULL)
            refuse(KHAOZ_ERROR_OUT_OF_MEMORY, KHAOZ_GPU_REASON_STALE, "The GPU handle namespace is exhausted");
        return next_++;
    }

    khaoz_gpu_handle next_{0x4700000000000001ULL};
    std::unordered_map<khaoz_gpu_handle, std::unique_ptr<vulkan::device>> devices_;
    std::unordered_map<khaoz_gpu_handle, resource> resources_;
};

} // namespace khaoz::gpu
