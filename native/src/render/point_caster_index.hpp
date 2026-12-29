#pragma once

#include "mesh_bounds.hpp"
#include "point_shadow_geometry.hpp"

#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render {

[[nodiscard]] bool touches_point_shell(mesh_shadow_bounds sphere, const point_shadow_shape& shape) noexcept;

// Finds the casters near a light. Sealing is linear in the casters, and a query walks only the columns the light
// reaches.
class point_caster_index {
  public:
    void reset() noexcept;
    void recycle_bounds(std::vector<mesh_shadow_bounds>& previous) noexcept;
    void add(mesh_shadow_bounds sphere);
    void seal();
    [[nodiscard]] uint32_t size() const noexcept { return static_cast<uint32_t>(bounds_.size()); }
    [[nodiscard]] std::span<const mesh_shadow_bounds> bounds() const noexcept { return bounds_; }
    // Seals on demand. Hits ascend and last until the next query.
    [[nodiscard]] std::span<const uint32_t> query(const point_shadow_shape& shape);
    [[nodiscard]] uint64_t touch_tests() const noexcept { return touch_tests_; }

  private:
    struct entry {
        uint64_t column;
        int32_t height; // The cell of its center along y.
        uint32_t index;
    };

    [[nodiscard]] std::size_t bucket_of(uint64_t column) const noexcept;
    void test(uint32_t index, const point_shadow_shape& shape);
    void gather_hits();

    std::vector<mesh_shadow_bounds> bounds_;
    std::vector<entry> added_;
    std::vector<entry> cells_;            // One bucket after the other.
    std::vector<uint32_t> bucket_starts_; // With the end of the last one.
    std::vector<uint32_t> oversize_;
    std::vector<uint64_t> touched_; // A bit for each caster the query found.
    std::size_t first_word_{};
    std::size_t end_word_{};
    std::vector<uint32_t> hits_;
    uint64_t touch_tests_{};
    bool sealed_{};
};

} // namespace khaoz::render
