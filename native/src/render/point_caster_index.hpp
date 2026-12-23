#pragma once

#include "mesh_bounds.hpp"
#include "point_shadow_geometry.hpp"

#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render {

[[nodiscard]] bool touches_point_shell(mesh_shadow_bounds sphere, const point_shadow_shape& shape) noexcept;

class point_caster_index {
  public:
    void reset() noexcept;
    void add(mesh_shadow_bounds sphere);
    void seal();
    [[nodiscard]] std::span<const uint32_t> query(const point_shadow_shape& shape);
    [[nodiscard]] uint64_t touch_tests() const noexcept { return touch_tests_; }

  private:
    struct entry {
        uint64_t key;
        uint32_t index;
    };

    void test(uint32_t index, const point_shadow_shape& shape);

    std::vector<mesh_shadow_bounds> bounds_;
    std::vector<entry> cells_;
    std::vector<uint32_t> oversize_;
    std::vector<uint32_t> hits_;
    uint64_t touch_tests_{};
};

} // namespace khaoz::render
