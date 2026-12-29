#pragma once

#include "terrain_outlines.hpp"
#include "wide_rational.hpp"

#include <cstdint>
#include <memory_resource>
#include <optional>
#include <span>
#include <vector>

namespace khaoz::worlddata::map {

struct terrain_feather_cell {
    std::int64_t x;
    std::int64_t z;
    std::uint32_t edge;

    auto operator<=>(const terrain_feather_cell&) const noexcept = default;
};

class terrain_feather_index {
  public:
    [[nodiscard]] static std::optional<terrain_feather_index> create(const fp::FpScope& scope,
                                                                     std::span<const terrain_outline_edge> edges,
                                                                     std::uint64_t available,
                                                                     std::pmr::memory_resource& memory);

    [[nodiscard]] std::optional<std::span<const terrain_feather_cell>> candidates(const fp::FpScope& scope,
                                                                                  wide_xz point) const noexcept;

    [[nodiscard]] std::uint64_t bytes() const noexcept { return 128U + 24U * entries_.size(); }

  private:
    explicit terrain_feather_index(std::pmr::memory_resource& memory) : entries_(&memory) {}

    std::pmr::vector<terrain_feather_cell> entries_;
};

} // namespace khaoz::worlddata::map
