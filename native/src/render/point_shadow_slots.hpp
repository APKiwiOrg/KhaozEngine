#pragma once

#include "point_shadow_geometry.hpp"

#include <array>
#include <cstdint>
#include <span>

namespace khaoz::render {

enum class point_base_work : uint8_t { none, fallback, transition };

struct point_shadow_slot {
    int64_t key{};
    uint32_t mode{};
    uint64_t requested{};
    uint64_t rendered_frame{};
    uint64_t signature{};
    uint64_t static_content{};
    bool dirty{};
    bool rendered{};
    bool known{};
    bool contains_transient{}; // Casters a transient row would have held.
    bool previously_moving{};
};

class point_shadow_slots {
  public:
    void install(uint32_t rows) noexcept;
    void release_dynamic() noexcept;
    void release_unrequested(uint64_t frame) noexcept;
    [[nodiscard]] int touch(const point_shadow_request& request, uint64_t frame) noexcept;
    [[nodiscard]] int acquire(const point_shadow_request& request, uint64_t frame) noexcept;
    [[nodiscard]] uint32_t in_use() const noexcept;
    [[nodiscard]] uint32_t size() const noexcept { return rows_; }
    [[nodiscard]] point_shadow_slot& at(int index) noexcept { return entries_[static_cast<std::size_t>(index)]; }
    [[nodiscard]] const point_shadow_slot& at(int index) const noexcept {
        return entries_[static_cast<std::size_t>(index)];
    }

  private:
    [[nodiscard]] auto rows() noexcept { return std::span{entries_}.first(rows_); }

    uint32_t rows_{};
    std::array<point_shadow_slot, point_shadow_row_limit> entries_{};
};

bool requires_point_transition(const point_shadow_slot& slot, const point_shadow_request& request) noexcept;
point_base_work plan_point_base(point_shadow_slot& slot, const point_shadow_request& request) noexcept;

} // namespace khaoz::render
