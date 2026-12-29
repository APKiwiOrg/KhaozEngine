#pragma once

#include <algorithm>
#include <array>
#include <cmath>
#include <cstddef>

namespace khaoz::render::gltf {

template <std::size_t Size> [[nodiscard]] bool finite(const std::array<float, Size>& values) noexcept {
    return std::all_of(values.begin(), values.end(), [](float value) { return std::isfinite(value); });
}

} // namespace khaoz::render::gltf
