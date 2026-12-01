#include "audio_tokens.hpp"

#include <atomic>

namespace khaoz::audio {

uint64_t next_mixer_token() noexcept {
    static std::atomic<uint64_t> next{1};
    auto token = next.load(std::memory_order_relaxed);
    while (token != 0 && !next.compare_exchange_weak(token, token + 1, std::memory_order_relaxed)) {
    }
    return token;
}

} // namespace khaoz::audio
