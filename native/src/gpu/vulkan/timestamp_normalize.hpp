#pragma once

#include <cstdint>
#include <limits>
#include <span>

namespace khaoz::vulkan {

struct timestamp_sample {
    uint64_t value;
    uint64_t available;
};

inline bool normalize_timestamps(std::span<const timestamp_sample> samples, uint32_t valid_bits,
                                 std::span<uint64_t> elapsed_ticks) noexcept {
    if (samples.empty() || elapsed_ticks.size() < samples.size() || valid_bits == 0 || valid_bits > 64)
        return false;
    constexpr auto widest = std::numeric_limits<uint64_t>::max();
    const auto mask = valid_bits == 64 ? widest : (uint64_t{1} << valid_bits) - 1;
    const auto delta = [&](size_t index) { return (samples[index].value - samples[index - 1].value) & mask; };
    uint64_t elapsed{};
    for (size_t index = 1; index < samples.size(); ++index) {
        const auto interval = delta(index);
        if (interval > widest - elapsed)
            return false;
        elapsed += interval;
    }
    for (size_t index = samples.size() - 1; index != 0; --index) {
        elapsed_ticks[index] = elapsed;
        elapsed -= delta(index);
    }
    elapsed_ticks.front() = 0;
    return true;
}

} // namespace khaoz::vulkan
