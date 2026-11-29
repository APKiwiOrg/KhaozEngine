#pragma once

#include "abi.hpp"

#include <memory>
#include <mutex>
#include <unordered_map>
#include <vector>

namespace khaoz::gpu {

class handles {
  public:
    template <class T> khaoz_gpu_handle add(khaoz_gpu_handle owner, khaoz_gpu_kind kind, std::shared_ptr<T> value) {
        std::lock_guard lock(mutex_);
        if (next_ == 0x4800000000000000ULL)
            refuse(KHAOZ_ERROR_OUT_OF_MEMORY, KHAOZ_GPU_REASON_STALE, "The GPU handle namespace is exhausted");
        const auto id = next_++;
        entries_.emplace(id, entry{owner, kind, std::move(value)});
        return id;
    }

    template <class T> std::shared_ptr<T> get(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_kind kind) {
        std::lock_guard lock(mutex_);
        return std::static_pointer_cast<T>(require(owner, id, kind).value);
    }

    template <class T> std::shared_ptr<T> try_get(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_kind kind) {
        std::unique_lock lock(mutex_, std::try_to_lock);
        if (!lock)
            return {};
        return std::static_pointer_cast<T>(require(owner, id, kind).value);
    }

    std::shared_ptr<void> remove(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
        std::lock_guard lock(mutex_);
        require(owner, id, static_cast<khaoz_gpu_kind>(0));
        return entries_.extract(id).mapped().value;
    }

    std::vector<std::shared_ptr<void>> detach_device(khaoz_gpu_handle id) {
        std::vector<std::shared_ptr<void>> children;
        std::lock_guard lock(mutex_);
        size_t count = 0;
        for (const auto& item : entries_)
            count += item.second.owner == id;
        children.reserve(count);
        for (auto current = entries_.begin(); current != entries_.end();) {
            if (current->second.owner == id) {
                children.push_back(std::move(current->second.value));
                current = entries_.erase(current);
            } else {
                ++current;
            }
        }
        entries_.erase(id);
        return children;
    }

  private:
    struct entry {
        khaoz_gpu_handle owner;
        khaoz_gpu_kind kind;
        std::shared_ptr<void> value;
    };

    const entry& require(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_kind kind) {
        const auto found = entries_.find(id);
        if (found == entries_.end())
            refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The GPU handle is invalid or has been released",
                   id);
        const auto& item = found->second;
        if ((kind != 0 && item.kind != kind) || (owner != 0 && item.kind == KHAOZ_GPU_KIND_DEVICE)) {
            throw refusal_error{KHAOZ_ERROR_WRONG_KIND,
                                {KHAOZ_GPU_REASON_KIND, 0, id, 0, 0, kind, item.kind},
                                "The GPU handle has the wrong kind"};
        }
        if (item.owner != owner) {
            throw refusal_error{KHAOZ_ERROR_WRONG_OWNER,
                                {KHAOZ_GPU_REASON_OWNER, 0, id, owner, item.owner, kind, item.kind},
                                "The resource belongs to another device"};
        }
        return item;
    }

    std::mutex mutex_;
    khaoz_gpu_handle next_{0x4700000000000001ULL};
    std::unordered_map<khaoz_gpu_handle, entry> entries_;
};

inline handles& registry() {
    // Explicit teardown proves queued work is idle before releasing children.
    static auto* const value = new handles;
    return *value;
}

} // namespace khaoz::gpu
