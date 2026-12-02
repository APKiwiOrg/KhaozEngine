#include "bmp_compatibility.hpp"

#include <cstring>

namespace khaoz::image {
namespace {

constexpr size_t file_header_bytes = 14;
constexpr size_t pixel_offset_field = 10;
constexpr size_t height_field = 22;
constexpr size_t depth_field = 28;
constexpr size_t compression_field = 30;
constexpr uint32_t bitmap_info_header_bytes = 40;
constexpr uint32_t bi_rgb = 0;
constexpr uint32_t bi_bitfields = 3;

uint32_t read_u32le(const uint8_t* data) noexcept {
    return uint32_t{data[0]} | (uint32_t{data[1]} << 8u) | (uint32_t{data[2]} << 16u) | (uint32_t{data[3]} << 24u);
}

bool has_supported_rows(uint32_t compression, uint32_t depth) noexcept {
    if (compression == bi_bitfields) {
        return depth == 16 || depth == 32;
    }
    return compression == bi_rgb &&
           (depth == 1 || depth == 4 || depth == 8 || depth == 16 || depth == 24 || depth == 32);
}

} // namespace

BmpCompatibility BmpCompatibility::read(std::span<const uint8_t> encoded, int height) noexcept {
    if (encoded.size() < compression_field + sizeof(uint32_t)) {
        return {};
    }
    const uint32_t dib_size = read_u32le(encoded.data() + file_header_bytes);
    if (dib_size < bitmap_info_header_bytes) {
        return {};
    }
    const uint32_t depth = uint32_t{encoded[depth_field]} | (uint32_t{encoded[depth_field + 1]} << 8u);
    const uint32_t compression = read_u32le(encoded.data() + compression_field);
    const size_t extra_masks = dib_size == bitmap_info_header_bytes && compression == bi_bitfields ? 12 : 0;
    return {
        .pixel_offset = read_u32le(encoded.data() + pixel_offset_field),
        .header_end = file_header_bytes + dib_size + extra_masks,
        .bits_per_pixel = depth,
        .top_down = height < 0 && has_supported_rows(compression, depth),
        .legacy_alpha = compression == bi_rgb && depth == 32,
    };
}

size_t BmpCompatibility::row_stride(uint32_t width) const noexcept {
    const uint64_t row_bits = uint64_t{width} * bits_per_pixel;
    return static_cast<size_t>(4 * ((row_bits + 31) / 32));
}

bool BmpCompatibility::has_rows(size_t length, size_t stride, size_t height) const noexcept {
    return pixel_offset >= header_end && pixel_offset <= length && height <= (length - pixel_offset) / stride;
}

void BmpCompatibility::copy_bottom_up(std::span<const uint8_t> encoded, uint8_t* scratch, size_t stride,
                                      uint32_t height) const noexcept {
    std::memcpy(scratch, encoded.data(), pixel_offset);
    const size_t raster_end = pixel_offset + stride * height;
    if (raster_end < encoded.size()) {
        std::memcpy(scratch + raster_end, encoded.data() + raster_end, encoded.size() - raster_end);
    }
    for (size_t i = 0; i < sizeof(height); ++i) {
        scratch[height_field + i] = static_cast<uint8_t>(height >> (8 * i));
    }
    for (size_t row = 0; row < height; ++row) {
        const size_t source = pixel_offset + row * stride;
        const size_t dest = pixel_offset + (height - 1 - row) * stride;
        std::memcpy(scratch + dest, encoded.data() + source, stride);
    }
}

void BmpCompatibility::restore_alpha(const uint8_t* encoded, uint8_t* rgba, size_t stride,
                                     size_t height) const noexcept {
    uint8_t any_alpha = 0;
    for (size_t row = 0; row < height; ++row) {
        const size_t source_row = top_down ? row : height - 1 - row;
        const uint8_t* source = encoded + pixel_offset + source_row * stride;
        uint8_t* dest = rgba + row * stride;
        for (size_t alpha = 3; alpha < stride; alpha += 4) {
            dest[alpha] = source[alpha];
            any_alpha |= source[alpha];
        }
    }
    // StbImageSharp treats an entirely zero BI_RGB alpha channel as padding.
    if (any_alpha == 0) {
        for (size_t alpha = 3; alpha < stride * height; alpha += 4) {
            rgba[alpha] = 255;
        }
    }
}

} // namespace khaoz::image
