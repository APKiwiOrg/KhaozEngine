#pragma once

#include "document.hpp"
#include "khaoz/khaoz_gltf.h"

#include <cstdint>
#include <span>

namespace khaoz::render::gltf::ffi {

void read_surfaces(const loaded_document& document, uint64_t binary_offset, std::span<khaoz_gltf_image> images,
                   std::span<khaoz_gltf_material> materials, khaoz_gltf_surface_counts& counts);

} // namespace khaoz::render::gltf::ffi
