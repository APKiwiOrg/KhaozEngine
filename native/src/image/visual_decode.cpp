#include "visual_decode.hpp"

#include "abi/last_error.hpp"
#include "bmp_compatibility.hpp"
#include "jpeg_scans.hpp"
#include "png_image_data.hpp"
#include "visual_decode_memory.hpp"

#include <limits>
#include <span>

#define STBI_NO_PNM
#define STBI_NO_STDIO
#define STB_IMAGE_STATIC
#define STB_IMAGE_IMPLEMENTATION
#define STBI_ASSERT(condition) ((void)sizeof(condition))
#define STBI_MALLOC(bytes) (::khaoz::image::current_memory->allocate(bytes))
#define STBI_REALLOC_SIZED(data, old_bytes, new_bytes) (::khaoz::image::current_memory->reallocate(data, new_bytes))
#define STBI_FREE(data) (::khaoz::image::current_memory->release(data))
#include <stb_image.h>

namespace khaoz::image {
namespace {

constexpr uint64_t rgba_channels = 4;
constexpr uint64_t unbounded = std::numeric_limits<uint64_t>::max();

khaoz_status refuse(khaoz_image_info& info, khaoz_status status, khaoz_image_reason reason,
                    const char* detail) noexcept {
    info.reason = static_cast<uint32_t>(reason);
    abi::set_last_error(detail);
    return status;
}

khaoz_status memory_result(const DecodeMemory& memory, khaoz_image_info& info) noexcept {
    info.native_peak_bytes = memory.native_peak();
    info.combined_peak_bytes = memory.combined_peak();
    info.required_peak_bytes = memory.required_peak();
    switch (memory.failure()) {
    case AllocationFailure::limit:
        return refuse(info, KHAOZ_ERROR_INSUFFICIENT_CAPACITY, KHAOZ_IMAGE_REASON_BUDGET,
                      "Image decode would exceed the peak byte limit.");
    case AllocationFailure::system:
        return refuse(info, KHAOZ_ERROR_OUT_OF_MEMORY, KHAOZ_IMAGE_REASON_CAPACITY,
                      "Image workspace allocation failed.");
    case AllocationFailure::none:
        return KHAOZ_OK;
    }
    return KHAOZ_ERROR_INTERNAL;
}

using ReadHeader = int (*)(stbi__context*, stbi_info_res*);

ReadHeader identify(stbi__context& stream, std::span<const uint8_t> bytes) noexcept {
    // stb's generic info path allocates JPEG and GIF workspaces before recognizing other formats.
    if (stbi__png_test(&stream)) {
        return stbi__png_info;
    }
    if (stbi__bmp_test(&stream)) {
        return stbi__bmp_info;
    }
    if (stbi__gif_test(&stream)) {
        return stbi__gif_info;
    }
    if (stbi__psd_test(&stream)) {
        return stbi__psd_info;
    }
    if (bytes.size() >= 2 && bytes[0] == 0xff && bytes[1] == 0xd8) {
        return stbi__jpeg_info;
    }
    if (stbi__hdr_test(&stream)) {
        return stbi__hdr_info;
    }
    return stbi__tga_test(&stream) ? stbi__tga_info : nullptr;
}

khaoz_status read_header(std::span<const uint8_t> encoded, khaoz_image_info& info, const DecodeMemory& memory,
                         BmpCompatibility& bmp) noexcept {
    stbi__context stream{};
    stbi__start_mem(&stream, encoded.data(), static_cast<int>(encoded.size()));
    const ReadHeader read = identify(stream, encoded);
    if (read == nullptr) {
        return refuse(info, KHAOZ_ERROR_UNSUPPORTED, KHAOZ_IMAGE_REASON_UNSUPPORTED,
                      "Unrecognized visual image format.");
    }

    if (read == stbi__png_info && png_has_cgbi(encoded.subspan(8))) {
        return refuse(info, KHAOZ_ERROR_UNSUPPORTED, KHAOZ_IMAGE_REASON_UNSUPPORTED,
                      "CgBI PNG channel order and premultiplied alpha are unsupported.");
    }

    stbi_info_res header{};
    const bool found = read(&stream, &header) != 0;
    if (const khaoz_status status = memory_result(memory, info); status != KHAOZ_OK) {
        return status;
    }
    if (found && header.type == STBI_type_bmp) {
        bmp = BmpCompatibility::read(encoded, header.y);
        if (bmp.top_down && header.y != std::numeric_limits<int>::min()) {
            header.y = -header.y;
        }
    }
    if (!found || header.x <= 0 || header.y <= 0) {
        return refuse(info, KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_IMAGE_REASON_MALFORMED, "Invalid visual image header.");
    }
    const auto width = static_cast<uint32_t>(header.x);
    const auto height = static_cast<uint32_t>(header.y);
    const uint64_t pixels = static_cast<uint64_t>(width) * height;
    if (pixels > static_cast<uint64_t>(std::numeric_limits<int>::max()) / rgba_channels) {
        return refuse(info, KHAOZ_ERROR_INSUFFICIENT_CAPACITY, KHAOZ_IMAGE_REASON_CAPACITY,
                      "Visual image exceeds the RGBA representation.");
    }
    info.width = width;
    info.height = height;
    info.rgba_bytes = pixels * rgba_channels;
    return KHAOZ_OK;
}

} // namespace

size_t jpeg_workspace_bytes() noexcept { return sizeof(stbi__jpeg); }

khaoz_status probe(const uint8_t* encoded, int length, khaoz_image_info& info) noexcept {
    DecodeMemory memory(unbounded);
    BmpCompatibility bmp;
    return read_header(std::span{encoded, static_cast<size_t>(length)}, info, memory, bmp);
}

khaoz_status decode(const uint8_t* encoded, int length, const khaoz_image_limits& limits, uint8_t* rgba,
                    uint64_t rgba_capacity, khaoz_image_info& info) noexcept {
    const bool bounded = limits.admission == KHAOZ_IMAGE_CALLER_BOUNDED;
    const uint64_t expected_pixels = static_cast<uint64_t>(limits.expected_width) * limits.expected_height;
    if (expected_pixels > static_cast<uint64_t>(std::numeric_limits<int>::max()) / rgba_channels ||
        (bounded && expected_pixels > limits.max_pixels) || rgba_capacity / rgba_channels < expected_pixels) {
        return refuse(info, KHAOZ_ERROR_INSUFFICIENT_CAPACITY, KHAOZ_IMAGE_REASON_CAPACITY,
                      "Visual image exceeds the permitted output size.");
    }
    DecodeMemory memory(bounded ? limits.max_peak_bytes : unbounded);
    if (!memory.reserve_output(expected_pixels * rgba_channels)) {
        return memory_result(memory, info);
    }
    const std::span bytes{encoded, static_cast<size_t>(length)};
    BmpCompatibility bmp;
    if (const khaoz_status status = read_header(bytes, info, memory, bmp); status != KHAOZ_OK) {
        return status;
    }
    if (info.width != limits.expected_width || info.height != limits.expected_height) {
        return refuse(info, KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_IMAGE_REASON_MALFORMED,
                      "Visual image dimensions differ from the admitted dimensions.");
    }
    if (count_jpeg_scans(bytes) > max_jpeg_scans) {
        return refuse(info, KHAOZ_ERROR_UNSUPPORTED, KHAOZ_IMAGE_REASON_UNSUPPORTED, "JPEG has more than 256 scans.");
    }

    const uint8_t* decode_bytes = encoded;
    size_t stride = 0;
    if (bmp.top_down || bmp.legacy_alpha) {
        stride = bmp.row_stride(info.width);
        if (!bmp.has_rows(bytes.size(), stride, info.height)) {
            return refuse(info, KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_IMAGE_REASON_MALFORMED,
                          "Visual BMP has incomplete pixel rows.");
        }
    }
    if (bmp.top_down) {
        auto* scratch = static_cast<uint8_t*>(memory.allocate(bytes.size()));
        if (scratch == nullptr) {
            return memory_result(memory, info);
        }
        // The pinned stb checks BMP height as unsigned before accounting for row order.
        bmp.copy_bottom_up(bytes, scratch, stride, info.height);
        decode_bytes = scratch;
    }

    int width = 0;
    int height = 0;
    uint8_t* pixels = stbi_load_from_memory(decode_bytes, length, &width, &height, nullptr, STBI_rgb_alpha);
    if (const khaoz_status status = memory_result(memory, info); status != KHAOZ_OK) {
        return status;
    }
    if (pixels == nullptr || static_cast<uint32_t>(width) != info.width ||
        static_cast<uint32_t>(height) != info.height || DecodeMemory::size(pixels) < info.rgba_bytes) {
        return refuse(info, KHAOZ_ERROR_INVALID_ARGUMENT, KHAOZ_IMAGE_REASON_MALFORMED,
                      "Visual image cannot produce its admitted RGBA raster.");
    }
    if (bmp.legacy_alpha) {
        bmp.restore_alpha(encoded, pixels, stride, info.height);
    }
    std::memcpy(rgba, pixels, static_cast<size_t>(info.rgba_bytes));
    return KHAOZ_OK;
}

} // namespace khaoz::image
