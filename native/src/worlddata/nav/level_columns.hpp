#pragma once

#include "path_world.hpp"

namespace khaoz::worlddata::nav {

/// What the level of a body depends on. Step and room are at least a millimetre.
struct body_size {
    float step;
    float room; ///< What it needs between two floors.
    float lift; ///< The most that it rests above the floor straight under it, on the steepest slope that it can walk.
};

/// The stands of one body in a list of blocks, or in the few blocks that a drop holds.
class level_columns {
  public:
    level_columns(const path_world& list, uint32_t body) noexcept
        : world_(&list), body_(body), size_(size_of(list, body)) {}
    /// Only these blocks answer. The list then says where columns lie and which blocks exist.
    level_columns(const path_world& list, uint32_t body, std::span<const std::shared_ptr<const block>> held) noexcept
        : world_(&list), held_(held), body_(body), holds_(true), size_(size_of(list, body)) {}

    [[nodiscard]] const path_world& world() const noexcept { return *world_; }
    [[nodiscard]] body_size size() const noexcept { return size_; }
    /// The body in the block of a column, or nothing for a column that is empty, closed or lacks its block.
    [[nodiscard]] const block_body* at(direction column) noexcept {
        const auto place = block_of(column.x, column.z);
        if (!known_ || place_ != place)
            enter(place);
        return found_;
    }
    /// The captured surfaces of the block that was asked last, when it is there.
    [[nodiscard]] const surface_columns* read() const noexcept { return read_; }
    /// The stand of a column that is nearest to a height. None in a column that is empty or lacks its block.
    [[nodiscard]] near_stand nearest(direction column, float height) noexcept {
        const auto* body = at(column);
        return body ? nearest_stand(*body, {in_block_of(column.x), in_block_of(column.z)}, height) : near_stand{};
    }
    /// Whether the last column that was asked lies in a block that exists and is not there.
    [[nodiscard]] bool missing() const noexcept { return missing_; }
    /// The first block that an answer needed and did not find.
    [[nodiscard]] std::optional<block_place> lacking() const noexcept { return lacking_; }
    void lack(block_place place) noexcept {
        if (!lacking_)
            lacking_ = place;
    }
    void ask_again() noexcept {
        lacking_.reset();
        known_ = known_ && found_;
    }
    /// Whether a block that counts as closed begins beside this column. The steps of a stand still lead there.
    [[nodiscard]] bool beside_closed(direction column) noexcept;
    /// For the next question. A closed block has no stand and no floor.
    void close_missing(bool close) noexcept { closes_ = close; }

  private:
    [[nodiscard]] static body_size size_of(const path_world& list, uint32_t body) noexcept;
    void enter(block_place place) noexcept;

    const path_world* world_;
    std::span<const std::shared_ptr<const block>> held_;
    uint32_t body_;
    bool holds_{};
    bool closes_{};
    bool known_{};
    bool missing_{};
    body_size size_;
    block_place place_{};
    const block_body* found_{};
    const surface_columns* read_{};
    std::optional<block_place> lacking_;
};

} // namespace khaoz::worlddata::nav
