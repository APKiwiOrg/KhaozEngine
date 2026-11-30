#pragma once

#include <cstdint>
#include <limits>
#include <span>

namespace khaoz::image {

inline uint32_t png_image_data_size(std::span<const uint8_t> chunks) noexcept {
    const auto read_word = [](std::span<const uint8_t> field) {
        return (uint32_t{field[0]} << 24U) | (uint32_t{field[1]} << 16U) | (uint32_t{field[2]} << 8U) |
               uint32_t{field[3]};
    };
    constexpr uint32_t idat = 0x49444154;
    constexpr uint32_t iend = 0x49454e44;
    constexpr uint32_t framing_bytes = 12;
    constexpr auto max_data_bytes = static_cast<uint32_t>(std::numeric_limits<int>::max());

    uint32_t total = 0;
    while (chunks.size() >= framing_bytes) {
        const uint32_t length = read_word(chunks);
        if (length > chunks.size() - framing_bytes) {
            return 0;
        }
        const uint32_t type = read_word(chunks.subspan(4));
        if (type == iend) {
            return total;
        }
        if (type == idat) {
            if (length > (1U << 30U) || length > max_data_bytes - total) {
                return 0;
            }
            total += length;
        }
        chunks = chunks.subspan(static_cast<size_t>(length) + framing_bytes);
    }
    return 0;
}

} // namespace khaoz::image
