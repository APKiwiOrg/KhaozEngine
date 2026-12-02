#pragma once

#include "khaoz/khaoz_image.h"

#include <cstddef>

namespace khaoz::image {

size_t jpeg_workspace_bytes() noexcept;

khaoz_status probe(const uint8_t* encoded, int length, khaoz_image_info& info) noexcept;
khaoz_status decode(const uint8_t* encoded, int length, const khaoz_image_limits& limits, uint8_t* rgba,
                    uint64_t rgba_capacity, khaoz_image_info& info) noexcept;

} // namespace khaoz::image
