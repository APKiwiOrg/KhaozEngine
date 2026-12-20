#pragma once

#include "abi/abi_guard.hpp"
#include "abi_u32.hpp"
#include "khaoz/khaoz_gpu.h"

#include <cstring>

namespace khaoz::gpu {

struct refusal_error final : std::exception {
    refusal_error(khaoz_status code, khaoz_gpu_refusal record, const char* diagnostic) noexcept
        : status(code), details(record), message(diagnostic) {}

    const char* what() const noexcept override { return message; }

    khaoz_status status;
    khaoz_gpu_refusal details;
    const char* message;
};

[[noreturn]] inline void refuse(khaoz_status status, khaoz_gpu_reason reason, const char* message,
                                khaoz_gpu_handle subject = 0) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(reason);
    details.subject = subject;
    throw refusal_error{status, details, message};
}

[[noreturn]] inline void refuse_driver(khaoz_status status, khaoz_gpu_reason reason, const char* message,
                                       int32_t driver_result, const char* driver_call = nullptr) {
    khaoz_gpu_refusal details{};
    details.reason = abi_u32(reason);
    details.driver_result = driver_result;
    details.driver_call = driver_call;
    throw refusal_error{status, details, message};
}

template <class T> T& output(T* value) {
    if (value == nullptr) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "An output pointer is required");
    }
    return *value;
}

template <class T> const T& descriptor(const T* value, khaoz_gpu_handle subject = 0) {
    uint32_t size{};
    if (value != nullptr)
        std::memcpy(&size, value, sizeof(size));
    if (size != sizeof(T) || value->version != KHAOZ_GPU_DESCRIPTOR_VERSION) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DESCRIPTOR, "Invalid GPU descriptor size or version",
               subject);
    }
    return *value;
}

} // namespace khaoz::gpu
