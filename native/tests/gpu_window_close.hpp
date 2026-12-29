#pragma once

#include "khaoz/khaoz_gpu.h"

#include <doctest/doctest.h>

namespace khaoz::gpu::test {

// A close that finds a present in flight waits for one second, then refuses and leaves the repeat to its caller.
inline khaoz_status close_window_device(khaoz_gpu_handle owner) {
    constexpr int attempts = 10;
    for (int attempt = 1;; ++attempt) {
        khaoz_gpu_refusal refusal{};
        const auto status = khaoz_gpu_device_destroy(owner, &refusal);
        if (status == KHAOZ_OK)
            return status;
        const doctest::String call{refusal.driver_call != nullptr ? refusal.driver_call : "none"};
        MESSAGE("Close ", attempt, " of the window device was refused with status ", static_cast<int>(status),
                ", reason ", static_cast<uint32_t>(refusal.reason), ", driver call ", call, ", driver result ",
                refusal.driver_result);
        if (refusal.reason != KHAOZ_GPU_REASON_WINDOW_CLOSE_INCONCLUSIVE || attempt == attempts)
            return status;
    }
}

} // namespace khaoz::gpu::test
