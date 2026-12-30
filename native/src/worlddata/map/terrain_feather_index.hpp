#pragma once

#include "terrain_byte_sizes.hpp"
#include "terrain_outlines.hpp"
#include "wide_rational.hpp"

#include <cstddef>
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

class terrain_feather_work {
  public:
    static constexpr std::uint64_t default_limit = 2'097'152;

    void charge(std::size_t edges);
    [[nodiscard]] std::uint64_t charged() const noexcept { return charged_; }

  private:
    std::uint64_t charged_ = 0;
};

class terrain_feather_index {
  public:
    static constexpr std::uint64_t selection_header_bytes = 128;

    [[nodiscard]] static std::optional<terrain_feather_index>
    create(const fp::FpScope& scope, std::span<const terrain_outline_edge> edges, std::uint64_t available,
           std::pmr::memory_resource& memory, scene_acquisition_admission::workspace* admission = nullptr);

    [[nodiscard]] std::optional<std::span<const terrain_feather_cell>> candidates(const fp::FpScope& scope,
                                                                                  wide_xz point) const noexcept;

    [[nodiscard]] std::uint64_t bytes() const noexcept { return terrain_byte_sizes::feather_cell * entries_.size(); }

  private:
    terrain_feather_index(std::pmr::memory_resource& memory, std::int32_t cells_per_metre)
        : entries_(&memory), cells_per_metre_(cells_per_metre) {}

    std::pmr::vector<terrain_feather_cell> entries_;
    std::int32_t cells_per_metre_;
};

class terrain_feather_workspace {
  public:
    [[nodiscard]] std::optional<terrain_feather_index>
    select(const fp::FpScope& scope, std::span<const terrain_outline_edge> edges, std::uint64_t available,
           std::pmr::memory_resource& memory, scene_acquisition_admission::workspace* admission = nullptr);

  private:
    // The reference's fixed allowance per table affects subsequent grid selection.
    std::uint64_t headers_ = 0;
};

} // namespace khaoz::worlddata::map
