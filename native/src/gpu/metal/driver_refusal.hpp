#pragma once

#include "gpu/abi.hpp"

#include <Foundation/Foundation.hpp>
#include <algorithm>

namespace khaoz::metal {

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
    auto bytes = std::min(std::strlen(message), sizeof(diagnostic) - 1);
    while (bytes != 0 && (static_cast<unsigned char>(message[bytes]) & 0xc0u) == 0x80u)
        --bytes;
    std::memcpy(diagnostic, message, bytes);
    diagnostic[bytes] = '\0';
    throw gpu::refusal_error{KHAOZ_ERROR_INVALID_ARGUMENT, details, diagnostic};
}

} // namespace khaoz::metal
