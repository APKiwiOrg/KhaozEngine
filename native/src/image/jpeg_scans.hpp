#pragma once

#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::image {

// stb passes over the whole frame once for each scan, so a dozen bytes of file can ask for a full pass.
inline constexpr size_t max_jpeg_scans = 256;

/** Counts at least every scan that stb would decode. Zero for anything but a JPEG. */
size_t count_jpeg_scans(std::span<const uint8_t> encoded) noexcept;

} // namespace khaoz::image
