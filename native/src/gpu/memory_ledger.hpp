#pragma once

#include "khaoz/khaoz_gpu.h"

#include <algorithm>
#include <cstdint>
#include <memory>
#include <mutex>
#include <utility>

namespace khaoz::gpu {

struct memory_payload {
    uint64_t buffers{};
    uint64_t textures{};
    // Retained staging and ring bytes. They overlap the payload of the same resource.
    uint64_t capacity{};
};

inline uint64_t texel_payload(const khaoz_gpu_texture_desc& desc, uint32_t layers, uint32_t texel_bytes) noexcept {
    uint64_t texels{};
    for (uint32_t mip = 0; mip < desc.mip_levels; ++mip)
        texels += uint64_t{std::max(1u, desc.width >> mip)} * std::max(1u, desc.height >> mip);
    return texels * layers * desc.sample_count * texel_bytes;
}

// Counts what the resources of one device asked for, until each resource is freed.
class memory_ledger {
  public:
    khaoz_gpu_device_memory read() const {
        const std::lock_guard lock(gate_);
        khaoz_gpu_device_memory result{};
        result.size = sizeof(result);
        result.version = KHAOZ_GPU_DESCRIPTOR_VERSION;
        result.buffer_payload_bytes = live_.buffers;
        result.texture_payload_bytes = live_.textures;
        result.staging_capacity_bytes = live_.capacity;
        result.peak_payload_bytes = peak_;
        result.resource_count = resources_;
        result.live_allocation_count = KHAOZ_GPU_ALLOCATION_COUNT_UNKNOWN;
        return result;
    }

  private:
    friend class memory_lease;

    void add(const memory_payload& payload) noexcept {
        const std::lock_guard lock(gate_);
        live_.buffers += payload.buffers;
        live_.textures += payload.textures;
        live_.capacity += payload.capacity;
        peak_ = std::max(peak_, live_.buffers + live_.textures);
        ++resources_;
    }

    void remove(const memory_payload& payload) noexcept {
        const std::lock_guard lock(gate_);
        live_.buffers -= payload.buffers;
        live_.textures -= payload.textures;
        live_.capacity -= payload.capacity;
        --resources_;
    }

    mutable std::mutex gate_;
    memory_payload live_;
    uint64_t peak_{};
    uint64_t resources_{};
};

// Completed GPU work can free a resource after its device, so the lease keeps the ledger alive.
class memory_lease {
  public:
    memory_lease() noexcept = default;
    memory_lease(std::shared_ptr<memory_ledger> ledger, const memory_payload& payload) noexcept
        : ledger_(std::move(ledger)), payload_(payload) {
        ledger_->add(payload_);
    }
    ~memory_lease() {
        if (ledger_ != nullptr)
            ledger_->remove(payload_);
    }
    memory_lease(memory_lease&& other) noexcept : ledger_(std::move(other.ledger_)), payload_(other.payload_) {}
    memory_lease& operator=(memory_lease&& other) noexcept {
        std::swap(ledger_, other.ledger_);
        std::swap(payload_, other.payload_);
        return *this;
    }

  private:
    std::shared_ptr<memory_ledger> ledger_;
    memory_payload payload_;
};

} // namespace khaoz::gpu
