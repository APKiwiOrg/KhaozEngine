#pragma once

#include "gpu/abi.hpp"

#include <Foundation/Foundation.hpp>
#include <algorithm>
#include <span>

namespace khaoz::metal {

inline void copy_diagnostic(const char* text, std::span<char> destination) noexcept {
    auto bytes = std::min(std::strlen(text), destination.size() - 1);
    while (bytes != 0 && (static_cast<unsigned char>(text[bytes]) & 0xc0u) == 0x80u)
        --bytes;
    std::memcpy(destination.data(), text, bytes);
    destination[bytes] = '\0';
}

[[noreturn]] inline void refuse_apple(khaoz_gpu_reason reason, const NS::Error* error, const char* operation,
                                      uint32_t stage = 0) {
    khaoz_gpu_refusal details{};
    details.reason = gpu::abi_u32(reason);
    details.shader_stage = stage;
    details.driver_call = operation;
    details.invalid_value = error == nullptr ? 0u : 1u;
    details.driver_result = error == nullptr ? 0 : static_cast<int32_t>(error->code());
    // Copy the autoreleased description before the entry point unwinds its pool.
    thread_local char diagnostic[4096];
    const auto* description = error == nullptr ? nullptr : error->localizedDescription();
    const auto* message = description == nullptr ? nullptr : description->utf8String();
    if (message == nullptr)
        message = "Metal returned no diagnostic.";
    copy_diagnostic(message, diagnostic);
    throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, diagnostic};
}

[[noreturn]] inline void refuse_command_queue(const char* device) {
    khaoz_gpu_refusal details{};
    details.reason = gpu::abi_u32(KHAOZ_GPU_REASON_DRIVER);
    details.driver_call = "newCommandQueue";
    // The device's own text dies with the refused device.
    thread_local char name[sizeof(khaoz_gpu_device_info::adapter_name)];
    copy_diagnostic(device, name);
    details.device_name = name;
    throw gpu::refusal_error{KHAOZ_ERROR_INTERNAL, details, "Could not open the Metal command queue"};
}

} // namespace khaoz::metal
