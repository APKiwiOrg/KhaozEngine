#pragma once

#include "abi.hpp"

namespace khaoz::gpu {

class validation_delivery {
  public:
    explicit validation_delivery(khaoz_gpu_handle owner) noexcept : owner_(owner) { current_ = this; }
    ~validation_delivery() { current_ = previous_; }
    validation_delivery(const validation_delivery&) = delete;
    validation_delivery& operator=(const validation_delivery&) = delete;

    static bool active() noexcept { return current_ != nullptr; }

    static void require_outside(khaoz_gpu_handle owner) {
        if (owner == 0)
            return;
        for (auto* scope = current_; scope != nullptr; scope = scope->previous_) {
            if (scope->owner_ == owner) {
                refuse(KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_GPU_REASON_VALIDATION_REENTRY,
                       "A validation sink reentered its GPU device", owner);
            }
        }
    }

  private:
    inline static thread_local const validation_delivery* current_{};
    khaoz_gpu_handle owner_;
    const validation_delivery* previous_ = current_;
};

} // namespace khaoz::gpu
