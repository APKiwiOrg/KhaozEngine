#pragma once

#include "map_window_oracle.hpp"

#include <array>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <set>

namespace map_window_oracle {

enum class finding : std::uint8_t {
    long_limit,
    unread_wall,
    unread_wall_at_other_floor,
    unavailable_plants,
    ambiguous_plants,
    unprepared_rooms,
    refused_scene,
    roof_from_beside,
    undrawn_roof_cell,
    short_limit,
    corrupt_reference,
    building_wall,
    roof,
    seat,
    refused_answer,
    other,
    count
};

/// A window with a side longer than this may meet a limit that the whole map does not.
inline constexpr double limited_side = 200;

/// Why the two answers are unequal, or nothing when they agree.
[[nodiscard]] std::optional<finding> finding_of(const comparison& answer, const scene_scope& scope);
[[nodiscard]] bool accepted(finding kind) noexcept;

class finding_groups {
  public:
    void observe(std::uint32_t seed, const comparison& answer, const scene_scope& scope);
    void report() const;
    void require_none(finding kind) const;
    void require_only_accepted() const;

  private:
    struct group {
        std::size_t windows{};
        std::set<std::uint32_t> seeds;
    };

    void add(finding kind, std::uint32_t seed);

    std::array<group, static_cast<std::size_t>(finding::count)> groups_;
};

} // namespace map_window_oracle
