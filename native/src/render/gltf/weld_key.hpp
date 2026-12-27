#pragma once

#include "geometry_vertex.hpp"

#include <array>
#include <cstdint>

namespace khaoz::render::gltf {

[[nodiscard]] std::int64_t quantize_weld_lane(float value, float scale) noexcept;

struct weld_key {
    explicit weld_key(const mesh_corner& corner) noexcept;
    [[nodiscard]] std::uint32_t hash() const;
    [[nodiscard]] std::uint32_t hash(std::uint64_t seed) const noexcept;

    friend bool operator==(const weld_key&, const weld_key&) = default;

  private:
    std::array<std::int64_t, 12> values_{};
    bool normal_;
    bool paint_;
};

} // namespace khaoz::render::gltf
