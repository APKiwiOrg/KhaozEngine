#pragma once

#include <atomic>

namespace khaoz::audio {

// The wake only signals a blocked source because retirement holds the mixer mutex.
struct DecodeWake {
    void (*signal)(void*) noexcept = nullptr;
    void* context = nullptr;
};

class DecodeCancellation {
    std::atomic_bool requested_{false};
    DecodeWake wake_;

  public:
    explicit DecodeCancellation(DecodeWake wake) noexcept : wake_(wake) {}

    bool requested() const noexcept { return requested_.load(std::memory_order_relaxed); }

    void request() noexcept {
        requested_.store(true, std::memory_order_relaxed);
        if (wake_.signal != nullptr) {
            wake_.signal(wake_.context);
        }
    }
};

inline bool decode_cancelled(const DecodeCancellation* cancellation) noexcept {
    return cancellation != nullptr && cancellation->requested();
}

} // namespace khaoz::audio
