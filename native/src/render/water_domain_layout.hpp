#pragma once

#include "khaoz/khaoz_assets.h"

#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::render {

// The triangles a bounded water domain of this size holds. A size no domain has is refused.
[[nodiscard]] uint32_t water_domain_triangles(uint32_t bytes, khaoz_assets_field field);

// Refuses the lanes of the header that these bytes cover when they do not announce the triangles.
void require_water_domain_header(uint32_t triangles, std::span<const std::byte> bytes, uint64_t offset);

} // namespace khaoz::render
