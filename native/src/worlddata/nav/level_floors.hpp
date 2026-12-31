#pragma once

#include "block.hpp"

namespace khaoz::worlddata::nav {

/// What the level of a body depends on, both at least a millimetre.
struct body_size {
    float step;
    float room; ///< What it needs between two floors.
};

/// The captured surfaces of one column for one body, and which of them carry a stand.
class column_floors {
  public:
    /// Surfaces above these stay out of every list of floors. No capture comes near that many.
    static constexpr uint32_t most = 32;

    column_floors() = default;
    column_floors(const surface_columns& read, const block_body& body, direction in_block) noexcept;

    [[nodiscard]] uint32_t count() const noexcept { return span_.count; }
    [[nodiscard]] float height(uint32_t floor) const noexcept { return read_->height(span_.first + floor); }
    [[nodiscard]] bool stands(uint32_t floor) const noexcept { return (stands_ >> floor & 1u) != 0; }

  private:
    const surface_columns* read_{};
    surface_span span_{};
    uint32_t stands_{};
};

/// Follows a level over floors that carry no stand. Such a floor does not say which level it belongs to, so this keeps
/// those that the level can have gone on to and those that can belong to another one.
class floor_trail {
  public:
    floor_trail() = default;
    /// Begins in the column of the last stand of the level.
    floor_trail(const column_floors& column, float stand, body_size body) noexcept;

    void go_on(const column_floors& from, body_size body, const column_floors& to) noexcept;
    /// Whether the floor under the feet may be another one than that of the level.
    [[nodiscard]] bool in_doubt(const column_floors& column, float feet, body_size body) const noexcept;

  private:
    /// Floors closer together than this leave no room for a body between them, however they slope in their column.
    [[nodiscard]] static bool apart(float a, float b, body_size body) noexcept;

    float last_{};
    uint32_t level_{}, other_{}; ///< One bit for each floor of the column, from below.
};

} // namespace khaoz::worlddata::nav
