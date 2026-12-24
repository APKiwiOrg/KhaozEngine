#pragma once

#include "abi.hpp"
#include "device_counter_values.hpp"

#include <array>
#include <atomic>
#include <limits>
#include <memory>
#include <mutex>
#include <new>
#include <optional>
#include <utility>
#include <vector>

namespace khaoz::gpu {

enum class handle_flag : uint32_t {
    staging = 1u << 8u,
    mapped = 1u << 9u,
    timestamp_batch_ended = 1u << 12u,
    device_lost = 1u << 13u,
    metal_device = 1u << 14u,
    counters = 1u << 15u,
    native_metal_device = 1u << 16u,
};

enum class pin_wait : uint8_t { immediate, slot };

inline constexpr uint32_t map_mode_shift = 10;
inline constexpr uint64_t map_mode_mask = 3u << map_mode_shift;

struct handle_record {
    khaoz_gpu_handle owner;
    uint64_t properties;

    uint32_t kind() const noexcept { return static_cast<uint32_t>(properties & 0xffu); }
    uint32_t payload() const noexcept { return static_cast<uint32_t>(properties >> 32u); }
    bool has(handle_flag flag) const noexcept { return (properties & static_cast<uint32_t>(flag)) != 0; }
    std::optional<uint32_t> map_mode() const noexcept {
        if (!has(handle_flag::mapped))
            return std::nullopt;
        return static_cast<uint32_t>((properties & map_mode_mask) >> map_mode_shift);
    }
};

struct device_loss {
    int32_t result;
    const char* call;
};

class handle_slots {
  public:
    khaoz_gpu_handle add(const handle_record& record, std::shared_ptr<void> value,
                         device_counter_values** counters = nullptr) {
        auto storage = counters != nullptr ? std::make_unique<device_counter_values>() : nullptr;
        const auto index = take_index();
        auto& entry = at(index);
        const auto token = prefix | (uint64_t{++entry.generation} << index_bits) | index;
        if (counters != nullptr) {
            if (entry.counters == nullptr)
                entry.counters = std::move(storage);
            *counters = entry.counters.get();
            (*counters)->reset();
        }
        entry.loss_call.store(nullptr);
        entry.owner.store(record.owner);
        entry.properties.store(record.properties |
                               (counters != nullptr ? static_cast<uint32_t>(handle_flag::counters) : 0u));
        const std::lock_guard lock(entry.value_gate);
        entry.value = std::move(value);
        entry.token.store(token);
        return token;
    }

    std::optional<handle_record> inspect(khaoz_gpu_handle id) const noexcept {
        const auto* entry = find(id);
        if (entry == nullptr || entry->token.load() != id)
            return std::nullopt;

        // Sequentially consistent loads bracket the metadata with its unique live generation.
        handle_record record{entry->owner.load(), entry->properties.load()};
        return entry->token.load() == id ? std::optional{record} : std::nullopt;
    }

    std::optional<device_loss> loss(khaoz_gpu_handle id) const noexcept {
        const auto record = inspect(id);
        if (!record || !record->has(handle_flag::device_lost))
            return std::nullopt;
        const auto& entry = at(index_of(id));
        const device_loss result{static_cast<int32_t>(record->payload()), entry.loss_call.load()};
        return entry.token.load() == id ? std::optional{result} : std::nullopt;
    }

    // The first lost call stays in the slot. Every reader that sees the loss flag sees that call.
    void name_loss(khaoz_gpu_handle id, const char* call) noexcept {
        const char* unnamed{};
        at(index_of(id)).loss_call.compare_exchange_strong(unnamed, call);
    }

    std::optional<khaoz_gpu_device_counters> read_counters(khaoz_gpu_handle id) const noexcept {
        const auto& entry = at(index_of(id));
        auto result = entry.counters->read();
        // A reset read synchronizes with slot reuse before the generation check.
        std::atomic_thread_fence(std::memory_order_acquire);
        return entry.token.load() == id ? std::optional{result} : std::nullopt;
    }

    std::shared_ptr<void> get(khaoz_gpu_handle id) const { return at(index_of(id)).value; }

    std::shared_ptr<void> pin(khaoz_gpu_handle id, pin_wait wait) const {
        const auto* entry = find(id);
        if (entry == nullptr)
            return {};
        std::unique_lock lock(entry->value_gate, std::defer_lock);
        if (wait == pin_wait::slot)
            lock.lock();
        else if (!lock.try_lock())
            return {};
        if (entry->token.load() != id)
            return {};
        return entry->value;
    }

    std::shared_ptr<void> remove(khaoz_gpu_handle id) noexcept { return recycle(index_of(id)); }

    void set_map(khaoz_gpu_handle id, std::optional<uint32_t> mode) noexcept {
        constexpr auto mapped = static_cast<uint32_t>(handle_flag::mapped);
        auto& bits = at(index_of(id)).properties;
        const auto map_bits = mode ? mapped | (uint64_t{*mode} << map_mode_shift) : 0;
        bits.store((bits.load() & ~(map_mode_mask | mapped)) | map_bits);
    }

    std::atomic_uint64_t& properties(khaoz_gpu_handle id) noexcept { return at(index_of(id)).properties; }

    std::vector<std::shared_ptr<void>> remove_owned(khaoz_gpu_handle owner) {
        std::vector<std::shared_ptr<void>> children;
        size_t count{};
        for (uint32_t index = 0; index < extent_; ++index)
            count += owned(at(index), owner);
        if (std::exchange(fail_next_owned_reserve_, false))
            throw std::bad_alloc{};
        children.reserve(count);
        for (uint32_t index = 0; index < extent_; ++index) {
            if (owned(at(index), owner))
                children.push_back(recycle(index));
        }
        return children;
    }

  private:
    friend class registry_test_access;

    static constexpr uint64_t prefix = 0x4700000000000000ULL;
    static constexpr uint64_t prefix_mask = 0xff00000000000000ULL;
    static constexpr uint32_t index_bits = 24;
    static constexpr uint32_t capacity = 1u << index_bits;
    static constexpr uint32_t page_size = 1u << 12u;
    static constexpr uint32_t no_free_index = std::numeric_limits<uint32_t>::max();
    static_assert(std::atomic_uint64_t::is_always_lock_free);

    struct slot {
        std::atomic_uint64_t token{};
        std::atomic_uint64_t owner{};
        std::atomic_uint64_t properties{};
        std::atomic<const char*> loss_call{};
        mutable std::mutex value_gate;
        std::shared_ptr<void> value;
        std::unique_ptr<device_counter_values> counters;
        uint32_t generation{};
        uint32_t next_free{};
    };

    using page = std::array<slot, page_size>;
    static_assert(std::atomic<page*>::is_always_lock_free);

    static uint32_t index_of(khaoz_gpu_handle id) noexcept { return static_cast<uint32_t>(id & (capacity - 1)); }

    const slot* find(khaoz_gpu_handle id) const noexcept {
        if ((id & prefix_mask) != prefix)
            return nullptr;
        const auto index = index_of(id);
        const auto* found_page = pages_[index / page_size].load(std::memory_order_acquire);
        return found_page == nullptr ? nullptr : &(*found_page)[index % page_size];
    }

    slot& at(uint32_t index) const noexcept {
        return (*pages_[index / page_size].load(std::memory_order_relaxed))[index % page_size];
    }

    uint32_t take_index() {
        if (free_ != no_free_index) {
            const auto index = free_;
            free_ = at(index).next_free;
            return index;
        }
        if (extent_ == capacity)
            refuse(KHAOZ_ERROR_OUT_OF_MEMORY, KHAOZ_GPU_REASON_STALE, "The GPU handle namespace is exhausted");
        auto& allocated_page = pages_.at(extent_ / page_size);
        if (allocated_page.load(std::memory_order_relaxed) == nullptr)
            allocated_page.store(new handle_slots::page{}, std::memory_order_release);
        return extent_++;
    }

    std::shared_ptr<void> recycle(uint32_t index) noexcept {
        auto& entry = at(index);
        const std::lock_guard lock(entry.value_gate);
        entry.token.store(0);
        if (entry.generation != std::numeric_limits<uint32_t>::max()) {
            entry.next_free = free_;
            free_ = index;
        }
        return std::move(entry.value);
    }

    static bool owned(const slot& entry, khaoz_gpu_handle owner) noexcept {
        return entry.token.load() != 0 && entry.owner.load() == owner;
    }

    // Published pages remain addressable while probes use their slots without the registry lock.
    std::array<std::atomic<page*>, capacity / page_size> pages_{};
    uint32_t extent_{};
    bool fail_next_owned_reserve_{};
    uint32_t free_{no_free_index};
};

} // namespace khaoz::gpu
