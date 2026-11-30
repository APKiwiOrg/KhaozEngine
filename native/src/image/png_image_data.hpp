#pragma once

#include <array>
#include <cstddef>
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

struct PngInflateLayout {
    uint32_t width;
    uint32_t height;
    uint32_t bits_per_pixel;
    bool interlaced;
};

inline uint32_t png_inflated_size(PngInflateLayout layout) noexcept {
    const uint64_t bits_per_pixel = layout.bits_per_pixel;
    const auto scanlines = [bits_per_pixel](uint64_t columns, uint64_t rows) {
        return columns == 0 ? uint64_t{0} : ((columns * bits_per_pixel + 7) / 8 + 1) * rows;
    };
    uint64_t bytes = 0;
    if (layout.interlaced) {
        constexpr std::array<uint32_t, 7> column_origins{0, 4, 0, 2, 0, 1, 0};
        constexpr std::array<uint32_t, 7> row_origins{0, 0, 4, 0, 2, 0, 1};
        constexpr std::array<uint32_t, 7> column_steps{8, 8, 4, 4, 2, 2, 1};
        constexpr std::array<uint32_t, 7> row_steps{8, 8, 8, 4, 4, 2, 2};
        const auto extent = [](uint32_t size, uint32_t origin, uint32_t step) {
            return size > origin ? (size - origin + step - 1) / step : uint32_t{0};
        };
        for (size_t pass = 0; pass < column_origins.size(); ++pass) {
            bytes += scanlines(extent(layout.width, column_origins[pass], column_steps[pass]),
                               extent(layout.height, row_origins[pass], row_steps[pass]));
        }
    } else {
        bytes = scanlines(layout.width, layout.height);
    }
    return bytes <= static_cast<uint64_t>(std::numeric_limits<int>::max()) ? static_cast<uint32_t>(bytes) : 0;
}

} // namespace khaoz::image
