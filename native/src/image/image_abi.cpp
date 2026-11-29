#include "khaoz/khaoz_image.h"

#include "abi/abi_guard.hpp"
#include "jpeg_thumbnail.hpp"
#include "visual_decode.hpp"

#include <limits>

namespace {

bool init_info(khaoz_image_info* info) noexcept {
    if (info == nullptr || info->struct_size < sizeof(khaoz_image_info) ||
        info->version != KHAOZ_IMAGE_RECORD_VERSION) {
        khaoz::abi::set_last_error("Invalid image info record.");
        return false;
    }
    const uint32_t size = info->struct_size;
    *info = {};
    info->struct_size = size;
    info->version = KHAOZ_IMAGE_RECORD_VERSION;
    return true;
}

khaoz_status validate_input(const uint8_t* encoded, uint64_t length, khaoz_image_info& info) noexcept {
    if (encoded == nullptr || length == 0) {
        info.reason = KHAOZ_IMAGE_REASON_MALFORMED;
        khaoz::abi::set_last_error("No encoded image bytes.");
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    if (length > static_cast<uint64_t>(std::numeric_limits<int>::max())) {
        info.reason = KHAOZ_IMAGE_REASON_CAPACITY;
        khaoz::abi::set_last_error("Encoded image exceeds the byte representation.");
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    }
    return KHAOZ_OK;
}

} // namespace

khaoz_status KHAOZ_CALL khaoz_image_visual_probe(const uint8_t* encoded, uint64_t encoded_bytes,
                                                 khaoz_image_info* out_info) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!init_info(out_info)) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        if (const khaoz_status status = validate_input(encoded, encoded_bytes, *out_info); status != KHAOZ_OK) {
            return status;
        }
        return khaoz::image::probe(encoded, static_cast<int>(encoded_bytes), *out_info);
    });
}

khaoz_status KHAOZ_CALL khaoz_image_visual_decode(const uint8_t* encoded, uint64_t encoded_bytes,
                                                  const khaoz_image_limits* limits, uint8_t* rgba,
                                                  uint64_t rgba_capacity, khaoz_image_info* out_info) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!init_info(out_info)) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        if (limits == nullptr || limits->struct_size < sizeof(khaoz_image_limits) ||
            limits->version != KHAOZ_IMAGE_RECORD_VERSION || limits->admission > KHAOZ_IMAGE_CALLER_BOUNDED ||
            limits->expected_width == 0 || limits->expected_height == 0 || (rgba == nullptr && rgba_capacity != 0)) {
            khaoz::abi::set_last_error("Invalid visual image decode arguments.");
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        if (const khaoz_status status = validate_input(encoded, encoded_bytes, *out_info); status != KHAOZ_OK) {
            return status;
        }
        return khaoz::image::decode(encoded, static_cast<int>(encoded_bytes), *limits, rgba, rgba_capacity, *out_info);
    });
}

khaoz_status KHAOZ_CALL khaoz_image_jpeg_thumbnail_probe(const uint8_t* encoded, uint64_t encoded_bytes,
                                                         khaoz_image_info* out_info) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!init_info(out_info)) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        if (const khaoz_status status = validate_input(encoded, encoded_bytes, *out_info); status != KHAOZ_OK) {
            return status;
        }
        return khaoz::image::probe_jpeg_thumbnail({encoded, static_cast<size_t>(encoded_bytes)}, *out_info);
    });
}

khaoz_status KHAOZ_CALL khaoz_image_jpeg_thumbnail_decode(const uint8_t* encoded, uint64_t encoded_bytes, uint8_t* rgba,
                                                          uint64_t rgba_capacity, khaoz_image_info* out_info) {
    return khaoz::abi::guard([&]() -> khaoz_status {
        if (!init_info(out_info)) {
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        if (rgba == nullptr && rgba_capacity != 0) {
            khaoz::abi::set_last_error("Invalid JPEG thumbnail output buffer.");
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        }
        if (const khaoz_status status = validate_input(encoded, encoded_bytes, *out_info); status != KHAOZ_OK) {
            return status;
        }
        return khaoz::image::decode_jpeg_thumbnail({encoded, static_cast<size_t>(encoded_bytes)}, rgba, rgba_capacity,
                                                   *out_info);
    });
}
