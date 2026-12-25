#pragma once

#include "handles.hpp"

namespace khaoz::gpu {

// Every refusal after a loss names the call that met it first, never the call that asks.
inline std::optional<khaoz_gpu_refusal> loss_record(khaoz_gpu_handle device) noexcept {
    const auto loss = registry().loss(device);
    if (!loss)
        return std::nullopt;
    khaoz_gpu_refusal record{};
    record.reason = abi_u32(KHAOZ_GPU_REASON_DEVICE_LOST);
    record.driver_result = loss->result;
    record.driver_call = loss->call;
    return record;
}

inline void require_not_lost(khaoz_gpu_handle device) {
    if (const auto record = loss_record(device))
        throw refusal_error{KHAOZ_ERROR_FAULTED, *record, "The GPU device is lost"};
}

inline void require_known_outcome(const handle_record& device, khaoz_gpu_handle id) {
    if (device.payload() != 0 && !device.has(handle_flag::device_lost))
        refuse(KHAOZ_ERROR_FAULTED, KHAOZ_GPU_REASON_DEVICE_STATE, "A previous GPU submit has an unknown outcome", id);
}

inline void require_unfaulted(khaoz_gpu_handle device) {
    const auto record = registry().inspect(0, device, KHAOZ_GPU_KIND_DEVICE);
    require_known_outcome(record, device);
    if (record.has(handle_flag::device_lost))
        require_not_lost(device);
}

// A call that still gives its result after a loss names the loss in its record.
inline void report_loss(khaoz_gpu_handle device, khaoz_gpu_refusal* refusal) noexcept {
    if (const auto record = loss_record(device); record && refusal != nullptr)
        *refusal = *record;
}

// A loss ends the body without a refusal. The refusal record still names it, on a call that succeeds.
template <class F> bool end_on_loss(khaoz_gpu_handle device, khaoz_gpu_refusal* refusal, F body) {
    try {
        body();
        return false;
    } catch (const refusal_error& error) {
        const bool from_driver =
            error.details.reason == KHAOZ_GPU_REASON_DEVICE_LOST || error.details.driver_call != nullptr;
        const auto record = from_driver ? loss_record(device) : std::nullopt;
        if (!record)
            throw;
        if (refusal != nullptr)
            *refusal = *record;
        return true;
    }
}

} // namespace khaoz::gpu
