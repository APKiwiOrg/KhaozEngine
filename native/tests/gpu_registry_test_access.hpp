#pragma once

#include "gpu/handles.hpp"
#include "gpu_mutex_observation.hpp"

#include <utility>

namespace khaoz::gpu {

class registry_test_access {
  public:
    static observed_mutex& gate(handles& owner) { return owner.mutex_; }

    static bool completes_with_gate_held(handles& owner, auto poll) {
        return mutex_test_access::completes_with_gate_held(owner.mutex_, std::move(poll));
    }

    template <class T>
    static std::shared_ptr<T> try_get(handles& table, khaoz_gpu_handle owner, khaoz_gpu_handle id, khaoz_gpu_kind kind,
                                      auto validated) {
        return table.try_get<T>(owner, id, kind, pin_wait::slot, std::move(validated));
    }

    static bool shares_slot(khaoz_gpu_handle first, khaoz_gpu_handle second) noexcept {
        return handle_slots::index_of(first) == handle_slots::index_of(second);
    }

    static khaoz_gpu_handle only_device(handles& owner) {
        std::lock_guard lock(owner.mutex_);
        khaoz_gpu_handle device{};
        for (uint32_t index = 0; index < owner.slots_.extent_; ++index) {
            const auto token = owner.slots_.at(index).token.load();
            const auto entry = owner.slots_.inspect(token);
            if (!entry || entry->kind() != abi_u32(KHAOZ_GPU_KIND_DEVICE))
                continue;
            if (device != 0)
                return 0;
            device = token;
        }
        return device;
    }

    static khaoz_gpu_device_counters read_counters(const handles& owner, khaoz_gpu_handle device, auto before_sample) {
        return owner.read_counters(device, std::move(before_sample));
    }

    static void fail_next_owned_reserve(handles& owner) {
        std::lock_guard lock(owner.mutex_);
        owner.slots_.fail_next_owned_reserve_ = true;
    }
};

} // namespace khaoz::gpu
