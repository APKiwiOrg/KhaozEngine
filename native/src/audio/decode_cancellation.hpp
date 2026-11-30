#pragma once

#include <atomic>

namespace khaoz::audio {

// The decoder polls a flag, so retirement needs no platform wait or callback dispatch.
using DecodeCancellation = std::atomic_bool;

inline bool decode_cancelled(const DecodeCancellation* cancellation) noexcept {
    return cancellation != nullptr && cancellation->load(std::memory_order_relaxed);
}

} // namespace khaoz::audio
