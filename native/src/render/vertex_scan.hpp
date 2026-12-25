#pragma once

#include "directional_cascade_math.hpp"
#include "mesh_bounds.hpp"

#include <array>
#include <cstddef>
#include <limits>
#include <span>

namespace khaoz::render {

inline constexpr std::size_t model_vertex_bytes = 64;
inline constexpr std::size_t outline_normal_bytes = 12;

// The bounding sphere of packed model vertices and whether any has a tangent. The bytes come in pieces of any size.
class vertex_scan {
  public:
    void add(std::span<const std::byte> bytes) noexcept;
    [[nodiscard]] mesh_shadow_bounds bounds() const noexcept;
    [[nodiscard]] bool has_tangents() const noexcept { return has_tangents_; }

  private:
    static constexpr float limit = std::numeric_limits<float>::max();

    void take(std::span<const std::byte, model_vertex_bytes> vertex) noexcept;

    cascade_vec min_{limit, limit, limit};
    cascade_vec max_{-limit, -limit, -limit};
    std::array<std::byte, model_vertex_bytes> partial_{};
    std::size_t held_{};
    bool has_tangents_{};
};

} // namespace khaoz::render
