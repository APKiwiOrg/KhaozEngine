#pragma once

#include "device.hpp"

#include <vector>

namespace khaoz::render::gfx {

// The caller supplies the source description and submits its writes before readback.
[[nodiscard]] std::vector<uint8_t> read_rgba(const device& gpu, texture_handle source, const texture_desc& source_desc);
[[nodiscard]] std::vector<uint8_t> read_r8(const device& gpu, texture_handle source, const texture_desc& source_desc);
[[nodiscard]] std::vector<uint8_t> read_r32(const device& gpu, texture_handle source, const texture_desc& source_desc);

} // namespace khaoz::render::gfx
