#pragma once

#include "handle_slots.hpp"
#include "observed_mutex.hpp"
#include "texture_hold.hpp"

#include <mutex>
#include <tuple>

namespace khaoz::gpu {

class backend_device;

enum class legacy_backend : uint8_t { vulkan, metal_unsupported, metal_native };

template <class T> struct handle_request {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle id;
    khaoz_gpu_kind kind;
};

class handles {
  public:
    khaoz_gpu_handle add_device(const std::shared_ptr<backend_device>& device,
                                device_counter_values** counters = nullptr);

    khaoz_gpu_device_counters read_counters(khaoz_gpu_handle device) const {
        return read_counters(device, [] {});
    }

    legacy_backend legacy_route(khaoz_gpu_handle id) const noexcept {
        const auto record = slots_.inspect(id);
        if (!record || record->owner != 0 || record->kind() != abi_u32(KHAOZ_GPU_KIND_DEVICE))
            return legacy_backend::vulkan;
        if (record->has(handle_flag::native_metal_device))
            return legacy_backend::metal_native;
        return record->has(handle_flag::metal_device) ? legacy_backend::metal_unsupported : legacy_backend::vulkan;
    }

    template <class T> khaoz_gpu_handle add(khaoz_gpu_handle owner, khaoz_gpu_kind kind, std::shared_ptr<T> value) {
        std::lock_guard lock(mutex_);
        return slots_.add({owner, abi_u32(kind)}, std::move(value));
    }

    template <class T>
    khaoz_gpu_handle add_memory(khaoz_gpu_handle owner, khaoz_gpu_kind kind, std::shared_ptr<T> value, uint32_t length,
                                bool staging) {
        uint64_t properties = (uint64_t{length} << 32u) | abi_u32(kind);
        if (staging)
            properties |= static_cast<uint32_t>(handle_flag::staging);
        std::lock_guard lock(mutex_);
        return slots_.add({owner, properties}, std::move(value));
    }

    template <class T> std::shared_ptr<T> get(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_kind kind) {
        std::lock_guard lock(mutex_);
        inspect(owner, id, kind);
        return std::static_pointer_cast<T>(slots_.get(id));
    }

    // Takes the handles of one call under one lock. A handle that get() would refuse comes back empty.
    template <class... T> std::tuple<std::shared_ptr<T>...> get_live(const handle_request<T>&... requests) {
        const std::lock_guard lock(mutex_);
        return {std::static_pointer_cast<T>(live(requests.owner, requests.id, requests.kind))...};
    }

    // Refuses an empty result of get_live() where the call would have used get().
    template <class T> std::shared_ptr<T> held_or_refused(const handle_request<T>& request, std::shared_ptr<T> held) {
        if (held == nullptr)
            return get<T>(request.owner, request.id, request.kind);
        return held;
    }

    template <class T>
    std::shared_ptr<T> try_get(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_kind kind,
                               pin_wait wait = pin_wait::immediate) {
        return try_get<T>(owner, id, kind, wait, [] {});
    }

    handle_record inspect(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_kind kind) const {
        const auto expected_kind = abi_u32(kind);
        const auto item = slots_.inspect(id);
        if (!item) {
            throw refusal_error{
                KHAOZ_ERROR_STALE_HANDLE,
                {KHAOZ_GPU_REASON_STALE, 0, id, 0, 0, expected_kind, 0, 0, 0, 0, 0, 0, 0, 0, nullptr, {}, nullptr},
                "The GPU handle is invalid or has been released"};
        }
        const auto actual_kind = item->kind();
        if ((expected_kind != 0 && actual_kind != expected_kind) ||
            (owner != 0 && actual_kind == abi_u32(KHAOZ_GPU_KIND_DEVICE))) {
            throw refusal_error{KHAOZ_ERROR_WRONG_KIND,
                                {KHAOZ_GPU_REASON_KIND,
                                 0,
                                 id,
                                 0,
                                 0,
                                 expected_kind,
                                 actual_kind,
                                 0,
                                 0,
                                 0,
                                 0,
                                 0,
                                 0,
                                 0,
                                 nullptr,
                                 {},
                                 nullptr},
                                "The GPU handle has the wrong kind"};
        }
        if (item->owner != owner) {
            throw refusal_error{KHAOZ_ERROR_WRONG_OWNER,
                                {KHAOZ_GPU_REASON_OWNER,
                                 0,
                                 id,
                                 owner,
                                 item->owner,
                                 expected_kind,
                                 actual_kind,
                                 0,
                                 0,
                                 0,
                                 0,
                                 0,
                                 0,
                                 0,
                                 nullptr,
                                 {},
                                 nullptr},
                                "The resource belongs to another device"};
        }
        return *item;
    }

    // The owning device mutex serializes map metadata publication and handle removal.
    void set_map(khaoz_gpu_handle id, std::optional<uint32_t> mode) noexcept { slots_.set_map(id, mode); }

    void clear_map_if_live(khaoz_gpu_handle id) noexcept {
        std::lock_guard lock(mutex_);
        if (slots_.inspect(id))
            slots_.set_map(id, std::nullopt);
    }

    // The backend lifetime gate keeps the pool token attached while publishing the batch.
    void set_timestamp_batch_state(khaoz_gpu_handle id, uint32_t count, bool ended) noexcept {
        const auto phase = ended ? static_cast<uint32_t>(handle_flag::timestamp_batch_ended) : 0u;
        slots_.properties(id).store((uint64_t{count} << 32u) | phase | abi_u32(KHAOZ_GPU_KIND_TIMESTAMP_POOL));
    }

    void end_timestamp_batch_if_live(khaoz_gpu_handle id, uint32_t count) noexcept {
        if (slots_.inspect(id))
            set_timestamp_batch_state(id, count, true);
    }

    struct device_fault_update {
        uint32_t value;
        bool lost;
        const char* call{};
    };

    std::optional<device_loss> loss(khaoz_gpu_handle device) const noexcept { return slots_.loss(device); }

    // The device gate or an active driver call keeps the token attached during fault publication.
    void set_device_fault(khaoz_gpu_handle id, device_fault_update update) noexcept {
        if (update.value == 0)
            return;
        const auto loss = update.lost ? static_cast<uint32_t>(handle_flag::device_lost) : 0u;
        if (update.lost)
            slots_.name_loss(id, update.call);
        auto& properties = slots_.properties(id);
        auto current = properties.load();
        const auto failure = (uint64_t{update.value} << 32u) | loss;
        do {
            if ((current & static_cast<uint32_t>(handle_flag::device_lost)) != 0 ||
                (!update.lost && (current >> 32u) != 0))
                return;
        } while (!properties.compare_exchange_weak(current, failure | static_cast<uint32_t>(current)));
    }

    std::shared_ptr<void> remove(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
        std::lock_guard lock(mutex_);
        inspect(owner, id, static_cast<khaoz_gpu_kind>(0));
        return slots_.remove(id);
    }

    bool names_texture(khaoz_gpu_handle id) const noexcept {
        const auto item = slots_.inspect(id);
        return item && item->kind() == abi_u32(KHAOZ_GPU_KIND_TEXTURE);
    }

    // Another handle to the same texture of any device, or none when the handle names no texture.
    shared_texture share_texture(khaoz_gpu_handle id) {
        const std::lock_guard lock(mutex_);
        const auto item = slots_.inspect(id);
        if (!item || item->kind() != abi_u32(KHAOZ_GPU_KIND_TEXTURE))
            return {};
        return {item->owner, slots_.add(*item, slots_.get(id))};
    }

    void drop_shared(khaoz_gpu_handle id) noexcept {
        std::shared_ptr<void> texture;
        const std::lock_guard lock(mutex_);
        if (slots_.inspect(id))
            texture = slots_.remove(id);
    }

    struct unpublished_presentation {
        khaoz_gpu_handle device;
        khaoz_gpu_handle framebuffer;
    };

    void rollback_presentation(unpublished_presentation tokens) noexcept {
        std::shared_ptr<void> device;
        std::shared_ptr<void> framebuffer;
        {
            std::lock_guard lock(mutex_);
            if (tokens.framebuffer != 0)
                framebuffer = slots_.remove(tokens.framebuffer);
            device = slots_.remove(tokens.device);
        }
    }

    std::vector<std::shared_ptr<void>> detach_device(khaoz_gpu_handle id) {
        std::lock_guard lock(mutex_);
        inspect(0, id, KHAOZ_GPU_KIND_DEVICE);
        auto children = slots_.remove_owned(id);
        slots_.remove(id);
        return children;
    }

  private:
    friend class registry_test_access;

    std::shared_ptr<void> live(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_kind kind) const {
        const auto item = slots_.inspect(id);
        return item && item->owner == owner && item->kind() == abi_u32(kind) ? slots_.get(id) : nullptr;
    }

    template <class T>
    std::shared_ptr<T> try_get(khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_kind kind, pin_wait wait,
                               auto validated) {
        inspect(owner, id, kind);
        validated();
        return std::static_pointer_cast<T>(slots_.pin(id, wait));
    }
    khaoz_gpu_device_counters read_counters(khaoz_gpu_handle device, auto before_sample) const {
        const auto record = inspect(0, device, KHAOZ_GPU_KIND_DEVICE);
        if (!record.has(handle_flag::counters))
            refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "Device counters are unavailable", device);
        before_sample();
        if (auto snapshot = slots_.read_counters(device))
            return *snapshot;
        refuse(KHAOZ_ERROR_STALE_HANDLE, KHAOZ_GPU_REASON_STALE, "The GPU device has been released", device);
    }

    observed_mutex mutex_;
    handle_slots slots_;
};

namespace detail {
inline constinit std::atomic<const handles*> registry_publication{};
static_assert(decltype(registry_publication)::is_always_lock_free);
} // namespace detail

inline const handles* published_registry() noexcept {
    return detail::registry_publication.load(std::memory_order_acquire);
}

inline handles& registry() {
    // Explicit teardown proves queued work is idle before releasing children.
    static auto* const value = [] {
        auto* instance = new handles;
        detail::registry_publication.store(instance, std::memory_order_release);
        return instance;
    }();
    return *value;
}

} // namespace khaoz::gpu
