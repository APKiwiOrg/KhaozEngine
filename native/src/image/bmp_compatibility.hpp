#pragma once

#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::image {

struct BmpCompatibility {
    static BmpCompatibility read(std::span<const uint8_t> encoded, int height) noexcept;

    size_t row_stride(uint32_t width) const noexcept;
    bool has_rows(size_t length, size_t stride, size_t height) const noexcept;
    void copy_bottom_up(std::span<const uint8_t> encoded, uint8_t* scratch, size_t stride,
                        uint32_t height) const noexcept;
    void restore_alpha(const uint8_t* encoded, uint8_t* rgba, size_t stride, size_t height) const noexcept;

    size_t pixel_offset = 0;
    size_t header_end = 0;
    uint32_t bits_per_pixel = 0;
    bool top_down = false;
    bool legacy_alpha = false;
};

} // namespace khaoz::image
