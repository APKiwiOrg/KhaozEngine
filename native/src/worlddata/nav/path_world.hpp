#pragma once

#include "block.hpp"
#include "block_walk.hpp"
#include "goal_cells.hpp"

namespace khaoz::worlddata::nav {

/// What every list of blocks of one path world has in common.
struct world_identity {
    column_frame frame{};
    uint32_t rules{};
    std::vector<body_identity> bodies;
    /// The squares that exist, by Z and X. The columns of another one are empty.
    std::vector<block_place> squares;
};

/// Where the middle of a column lies.
struct column_centers {
    float cell_size, origin_x, origin_z;

    [[nodiscard]] ground_point at(int x, int z) const noexcept {
        return {origin_x + (static_cast<float>(x) + 0.5F) * cell_size,
                origin_z + (static_cast<float>(z) + 0.5F) * cell_size};
    }
};

/// The label that an area joins in a block that exists and is not loaded.
inline constexpr uint8_t not_loaded = 255;

/// A connected area of one block that a step or a link joins with one of another block.
struct area_join {
    uint8_t own;
    block_place to;
    uint8_t other;
    friend auto operator<=>(const area_join&, const area_join&) = default;
};

/// A loaded block with what its steps, notes and links find in the blocks around it.
struct joined_block {
    /// The blocks that it leads into, by place. The joins hold as long as these stay the same.
    std::vector<block_place> leads_to;
    std::vector<std::vector<area_join>> joins; ///< For each body.
};

struct loaded_block {
    block_place place;
    const block_body* bodies;
    std::shared_ptr<const block> facts;
    std::shared_ptr<const joined_block> joined;
    uint64_t since{};
    /// One bit for each direction in which a body here can touch a block that exists and is not loaded.
    uint8_t rim{};
};

/// An immutable list of the blocks resident in a path world.
class path_world : public retired_nav {
  public:
    /// A world without a loaded block. Throws piece_refused.
    [[nodiscard]] static std::shared_ptr<const path_world> create(world_identity identity,
                                                                  std::weak_ptr<nav_retirement> queue = {});
    /// Applies one edit to the inventory and checks which blocks can be used together.
    [[nodiscard]] std::shared_ptr<const path_world> with(std::span<const std::shared_ptr<const block>> put,
                                                         std::span<const block_place> remove = {},
                                                         std::weak_ptr<nav_retirement> queue = {}) const;

    [[nodiscard]] const world_identity& identity() const noexcept { return *identity_; }
    [[nodiscard]] std::span<const loaded_block> blocks() const noexcept { return blocks_; }
    [[nodiscard]] uint64_t generation() const noexcept { return generation_; }
    [[nodiscard]] const loaded_block* find(block_place place) const noexcept;
    [[nodiscard]] const loaded_block* stored(block_place place) const noexcept;
    /// Whether a body on some loaded block can touch one that exists and is not loaded.
    [[nodiscard]] bool has_rim() const noexcept { return has_rim_; }
    /// Whether the world has this block, loaded or not. Beyond the edge and in other squares every column is empty.
    [[nodiscard]] bool exists(block_place place) const noexcept;

    /// Where the columns of a whole map of this world would begin and end.
    [[nodiscard]] const capture_extent& extent() const noexcept { return extent_; }
    /// The column of the path world where the edge begins.
    [[nodiscard]] direction first_column() const noexcept { return first_; }
    /// The columns up to the edge.
    [[nodiscard]] direction size() const noexcept { return {grid_.grid.width, grid_.grid.height}; }
    /// The column that holds a point, counted from the edge as a whole map counts its cells.
    [[nodiscard]] std::optional<direction> column_of(float x, float z) const noexcept;
    [[nodiscard]] column_centers centers() const noexcept {
        const auto& frame = identity_->frame;
        return {frame.cell_size, frame.origin_x, frame.origin_z};
    }
    [[nodiscard]] goal_box region(khaoz_nav_vector anchor, float extent) const noexcept;
    /// Without the blocks and what they share.
    [[nodiscard]] std::size_t storage_bytes() const noexcept;

  private:
    path_world() = default;
    void check_block(const block& added) const;
    void index_blocks();
    void check_revisions();
    /// Looks again at what lies around the blocks near these places.
    void find_rim(std::span<const block_place> changed);
    [[nodiscard]] uint8_t rim_of(block_place place) const noexcept;
    [[nodiscard]] std::size_t first_slot(block_place place) const noexcept;

    std::shared_ptr<const world_identity> identity_;
    cell_grid grid_; ///< Every column up to the edge.
    capture_extent extent_;
    direction first_{};
    /// How many blocks away the widest body can touch one.
    int rim_reach_{};
    bool has_rim_{};
    std::vector<loaded_block> blocks_;
    std::vector<uint32_t> table_;
    unsigned shift_{};
    uint64_t generation_{};
};

/// Follows every step, note and link of a block into others. Throws piece_refused where a stand is missing.
[[nodiscard]] joined_block join_block(const path_world& world, const block& facts);

} // namespace khaoz::worlddata::nav
