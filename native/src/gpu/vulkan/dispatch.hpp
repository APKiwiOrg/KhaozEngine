#pragma once

#include "device.hpp"
#include "gpu/dispatch.hpp"
#include "gpu/handles.hpp"
#include "gpu/validation_delivery.hpp"

#include <exception>
#include <tuple>
#include <utility>

namespace khaoz::vulkan {

inline auto vulkan_device(std::shared_ptr<gpu::backend_device> value) {
    if (value != nullptr && value->backend() != gpu::backend_kind::vulkan)
        gpu::refuse(KHAOZ_ERROR_UNSUPPORTED, KHAOZ_GPU_REASON_UNSUPPORTED, "This entry point requires a Vulkan device");
    return std::static_pointer_cast<device>(std::move(value));
}

inline auto device_for(khaoz_gpu_handle id) {
    return vulkan_device(gpu::registry().get<gpu::backend_device>(0, id, KHAOZ_GPU_KIND_DEVICE));
}

inline auto try_device_for(khaoz_gpu_handle id) {
    return vulkan_device(gpu::registry().try_get<gpu::backend_device>(0, id, KHAOZ_GPU_KIND_DEVICE));
}

template <class F> khaoz_status with_owner(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal, F body) noexcept {
    return gpu::call(refusal, [&] {
        gpu::validation_delivery::require_outside(owner);
        body();
    });
}

struct deliver_validation_on_exit {
    device& owner;
    bool skip_if_busy{};
    ~deliver_validation_on_exit() { owner.deliver_validation(skip_if_busy); }
};

template <class F> void translate_device_loss(device& owner, F body) {
    try {
        body();
    } catch (const gpu::refusal_error& error) {
        if (error.details.driver_result == VK_ERROR_DEVICE_LOST)
            owner.queue_check(VK_ERROR_DEVICE_LOST, {error.details.driver_call, error.message});
        throw;
    }
}

// A lost device still answers here. A creation that needs the driver requires a live device in its body.
template <class F> khaoz_status with_device(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal, F body) noexcept {
    return with_owner(owner, refusal, [&] {
        const auto device = device_for(owner);
        const deliver_validation_on_exit delivery{*device};
        std::unique_lock lock(device->mutex);
        device->require_operational();
        translate_device_loss(*device, [&] { body(*device, lock); });
    });
}

// A loss drops the rest of the work without a refusal. The body requires a live device after its argument checks.
template <class F> khaoz_status with_work(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal, F body) noexcept {
    return with_owner(owner, refusal, [&] {
        gpu::end_on_loss(owner, refusal, [&] {
            const auto device = device_for(owner);
            const deliver_validation_on_exit delivery{*device};
            std::unique_lock lock(device->mutex);
            device->require_operational();
            translate_device_loss(*device, [&] { body(*device, lock); });
        });
    });
}

template <class F> khaoz_status with_submission(khaoz_gpu_handle owner, khaoz_gpu_refusal* refusal, F body) noexcept {
    return with_owner(owner, refusal, [&] {
        gpu::end_on_loss(owner, refusal, [&] {
            const auto device = device_for(owner);
            const deliver_validation_on_exit delivery{*device};
            std::unique_lock queue(device->submission_gate);
            device->require_queue_available();
            std::unique_lock state(device->mutex);
            device->require_operational();
            translate_device_loss(*device, [&] { body(*device, submission_admission{queue, state}); });
        });
    });
}

template <class F> auto create_child_unlocked(device& owner, device_state_lock& lock, F create) {
    owner.require_live();
    decltype(create()) value;
    std::exception_ptr failure;
    try {
        value = owner.while_unlocked(lock, std::move(create));
    } catch (...) {
        failure = std::current_exception();
    }

    try {
        if (owner.is_lost() || !failure)
            owner.require_live();
        if (failure)
            std::rethrow_exception(failure);
    } catch (...) {
        if (value != nullptr)
            owner.release_child(lock, std::move(value));
        throw;
    }
    return value;
}

template <class T, class F>
khaoz_gpu_handle publish_child(device& owner, device_state_lock& lock, std::shared_ptr<T> child, F publish) {
    try {
        return publish(child);
    } catch (...) {
        owner.release_child(lock, std::move(child));
        throw;
    }
}

inline auto buffer_for(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return gpu::registry().get<buffer>(owner, id, KHAOZ_GPU_KIND_BUFFER);
}

inline auto fence_for(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return gpu::registry().get<fence>(owner, id, KHAOZ_GPU_KIND_FENCE);
}

inline auto commands_for(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    return gpu::registry().get<command_list>(owner, id, KHAOZ_GPU_KIND_COMMANDS);
}

struct command_identity {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle list;
};

class command_list_lock {
  public:
    command_list_lock(device& owner, device_state_lock& lock, command_identity commands)
        : gate_(commands_for(commands.owner, commands.list)->gate), serial_(*gate_, std::try_to_lock) {
        if (serial_)
            return;
        lock.unlock();
        serial_.lock();
        lock.lock();
        owner.require_operational();
    }

  private:
    std::shared_ptr<std::mutex> gate_;
    std::unique_lock<std::mutex> serial_;
};

template <class F> khaoz_status with_commands(command_identity commands, khaoz_gpu_refusal* refusal, F body) noexcept {
    return with_work(commands.owner, refusal, [&](device& owner, auto& lock) {
        const command_list_lock serial(owner, lock, commands);
        body(owner, lock);
    });
}

inline void require_recording(const command_list& list, khaoz_gpu_handle id) {
    if (list.active == nullptr || list.sealed) {
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_NOT_RECORDING, "The command list is not recording",
                    id);
    }
    if (list.encoding_timestamps)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RECORDING, "The command list is busy", id);
}

// The list of a call and the object it binds, under one registry lock. A wait for the list pins neither.
template <class... T> class list_call {
  public:
    list_call(device& owner, device_state_lock& lock, command_identity commands, gpu::handle_request<T>... bound) {
        take(commands, bound...);
        serial_ = std::unique_lock(*list_->gate, std::try_to_lock);
        if (serial_)
            return;
        waited_ = list_->gate;
        list_.reset();
        bound_ = {};
        owner.while_unlocked(lock, [&] { serial_ = std::unique_lock(*waited_); });
        owner.require_operational();
        take(commands, bound...);
    }

    command_list& list() const noexcept { return *list_; }
    std::tuple<std::shared_ptr<T>...>& bound() noexcept { return bound_; }

  private:
    void take(command_identity commands, const gpu::handle_request<T>&... bound) {
        const gpu::handle_request<command_list> request{commands.owner, commands.list, KHAOZ_GPU_KIND_COMMANDS};
        std::apply(
            [&](auto list, auto... rest) {
                list_ = gpu::registry().held_or_refused(request, std::move(list));
                bound_ = {std::move(rest)...};
            },
            gpu::registry().get_live(request, bound...));
    }

    std::shared_ptr<command_list> list_;
    std::tuple<std::shared_ptr<T>...> bound_;
    std::shared_ptr<std::mutex> waited_;
    std::unique_lock<std::mutex> serial_;
};

template <class F> khaoz_status with_list(command_identity commands, khaoz_gpu_refusal* refusal, F body) noexcept {
    return with_work(commands.owner, refusal, [&](device& owner, auto& lock) {
        const list_call<> call(owner, lock, commands);
        body(call.list());
    });
}

// The body asks for the bound object where its refusal belongs.
template <class T, class F>
khaoz_status with_list(command_identity commands, const gpu::handle_request<T>& bound, khaoz_gpu_refusal* refusal,
                       F body) noexcept {
    return with_work(commands.owner, refusal, [&](device& owner, auto& lock) {
        list_call<T> call(owner, lock, commands, bound);
        body(call.list(), [&] { return gpu::registry().held_or_refused(bound, std::move(std::get<0>(call.bound()))); });
    });
}

inline auto require_recording(khaoz_gpu_handle owner, khaoz_gpu_handle id) {
    const auto list = commands_for(owner, id);
    require_recording(*list, id);
    return list->active;
}

inline recording& require_live_recording(const command_list& list, command_identity commands) {
    require_recording(list, commands.list);
    gpu::require_not_lost(commands.owner);
    return *list.active;
}

// The caller checked under the same device lock that the device is operational.
inline auto require_live_recording(command_identity commands) {
    auto work = require_recording(commands.owner, commands.list);
    gpu::require_not_lost(commands.owner);
    return work;
}

inline void require_map_mode(uint32_t mode) {
    if (mode > gpu::abi_u32(KHAOZ_GPU_MAP_READ_WRITE)) {
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "The map mode is invalid");
    }
}

struct map_request {
    khaoz_gpu_handle id;
    uint32_t mode;
};

inline void require_map_closed(std::optional<uint32_t> existing, map_request request) {
    if (existing) {
        khaoz_gpu_refusal details{};
        details.reason = gpu::abi_u32(KHAOZ_GPU_REASON_ALREADY_MAPPED);
        details.subject = request.id;
        details.existing_map_mode = *existing;
        details.requested_map_mode = request.mode;
        throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The staging resource is already mapped"};
    }
}

inline void require_unmapped(const buffer& target, khaoz_gpu_handle id) {
    if (const auto existing = target.mapping_mode()) {
        khaoz_gpu_refusal details{};
        details.reason = gpu::abi_u32(KHAOZ_GPU_REASON_USED_WHILE_MAPPED);
        details.subject = id;
        details.existing_map_mode = *existing;
        throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, "The operation refers to an open staging map"};
    }
}

inline void require_staging(const buffer& target, khaoz_gpu_handle id) {
    if (!target.staging)
        gpu::refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_STAGING, "The buffer requires staging usage", id);
}

} // namespace khaoz::vulkan
