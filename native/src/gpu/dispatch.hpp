#pragma once

#include "abi.hpp"

namespace khaoz::gpu {

template <class F> khaoz_status call(khaoz_gpu_refusal* refusal, F body) noexcept {
    if (refusal != nullptr)
        *refusal = {};
    return abi::guard([&]() -> khaoz_status {
        // One exit, so MSVC's C4702 stays quiet when an inlined body always refuses.
        khaoz_status status = KHAOZ_OK;
        try {
            body();
        } catch (const refusal_error& error) {
            if (refusal != nullptr)
                *refusal = error.details;
            abi::set_last_error(error.message);
            status = error.status;
        }
        return status;
    });
}

struct byte_window {
    uint32_t offset;
    uint32_t length;
};

inline void require_range(uint32_t size, byte_window window, khaoz_gpu_handle id) {
    if (window.offset > size || window.length > size - window.offset) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_RANGE, "The byte range exceeds the buffer", id);
    }
}

inline void require_data(const void* data, uint32_t length) {
    if (data == nullptr && length != 0) {
        refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_INVALID_ARGUMENT, "A nonempty span needs data");
    }
}

} // namespace khaoz::gpu
