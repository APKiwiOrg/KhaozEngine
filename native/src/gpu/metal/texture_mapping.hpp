#pragma once

#include "image.hpp"

namespace khaoz::metal {

class device;

struct staging_target {
    khaoz_gpu_handle owner;
    khaoz_gpu_handle id;
    const texture& image;
};

void write_staging_texture(device& adapter, staging_target target, const khaoz_gpu_texture_region& region,
                           const void* data, uint64_t row_bytes);

} // namespace khaoz::metal
