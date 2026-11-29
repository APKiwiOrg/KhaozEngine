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
                                khaoz_gpu_handle subject = 0, int32_t driver_result = 0) {
    throw refusal_error{status, {abi_u32(reason), driver_result, subject, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0}, message};
}

template <class T> T& output(T* value) {
    if (value == nullptr) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "An output pointer is required");
    }
    return *value;
}

template <class T> const T& descriptor(const T* value) {
    uint32_t size{};
    if (value != nullptr)
        std::memcpy(&size, value, sizeof(size));
    if (size != sizeof(T) || value->version != KHAOZ_GPU_DESCRIPTOR_VERSION) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_DESCRIPTOR, "Invalid GPU descriptor size or version");
    }
    return *value;
}

} // namespace khaoz::gpu
