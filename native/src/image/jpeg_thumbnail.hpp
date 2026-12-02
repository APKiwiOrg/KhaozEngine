#pragma once

#include "khaoz/khaoz_image.h"

#include <span>

namespace khaoz::image {

khaoz_status probe_jpeg_thumbnail(std::span<const uint8_t> encoded, khaoz_image_info& info);
khaoz_status decode_jpeg_thumbnail(std::span<const uint8_t> encoded, uint8_t* rgba, uint64_t capacity,
                                   khaoz_image_info& info);

} // namespace khaoz::image
