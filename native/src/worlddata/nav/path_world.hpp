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
    block_place to;
    uint8_t own, other;
    friend auto operator<=>(const area_join&, const area_join&) = default;
};

/// A loaded block with what its steps, notes and links find in the blocks around it.
struct joined_block {
    std::shared_ptr<const block> facts;
    /// The blocks that it leads into, by place. The joins hold as long as these stay the same.
    std::vector<block_place> leads_to;
    std::vector<std::vector<area_join>> joins; ///< For each body.
};

struct loaded_block {
    block_place place;
    const block_body* bodies;
    std::shared_ptr<const joined_block> joined;
};

/// The connected areas of the loaded blocks for one body, joined over the list. An area that a question cannot go
/// through has no cells: a large one, one that leads into a block that is not loaded, and one that shares its label.
class joined_areas {
  public:
    struct part {
        uint32_t area, next; ///< The parts of an area form a ring.
        uint32_t block, cells, parts;
        uint8_t label;
    };

    void build(const class path_world& world, uint32_t body);
    [[nodiscard]] uint32_t area_of(std::size_t block, uint8_t label) const noexcept {
        return parts_[first_[block] + label].area;
    }
    [[nodiscard]] std::size_t small_area(uint32_t area) const noexcept;
    [[nodiscard]] const part& at(uint32_t part) const noexcept { return parts_[part]; }
    [[nodiscard]] std::size_t storage_bytes() const noexcept;

  private:
    [[nodiscard]] uint32_t root(uint32_t part) noexcept;
    void join(uint32_t a, uint32_t b) noexcept;

    std::vector<uint32_t> first_;
    std::vector<part> parts_;
};

/// The blocks of a path world that are loaded, in a list that never changes. A search keeps the list that it began on.
class path_world {
  public:
    /// A world without a loaded block. Throws piece_refused.
    [[nodiscard]] static std::shared_ptr<const path_world> create(world_identity identity);
    /// A list with these blocks as well, each in place of the one that was there. It shares its blocks with this list,
    /// which stays as it is. Throws piece_refused, also when a block leads to a stand that another one does not have.
    [[nodiscard]] std::shared_ptr<const path_world> with(std::span<const std::shared_ptr<const block>> put) const;

    [[nodiscard]] const world_identity& identity() const noexcept { return *identity_; }
    [[nodiscard]] std::span<const loaded_block> blocks() const noexcept { return blocks_; }
    [[nodiscard]] const loaded_block* find(block_place place) const noexcept;
    /// Whether the world has this block, loaded or not. Beyond the edge and in other squares every column is empty.
    [[nodiscard]] bool exists(block_place place) const noexcept;
    [[nodiscard]] const joined_areas& areas(uint32_t body) const noexcept { return areas_[body]; }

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
    [[nodiscard]] std::size_t first_slot(block_place place) const noexcept;

    std::shared_ptr<const world_identity> identity_;
    cell_grid grid_; ///< Every column up to the edge.
    capture_extent extent_;
    direction first_{};
    std::vector<loaded_block> blocks_;
    std::vector<uint32_t> table_;
    unsigned shift_{};
    std::vector<joined_areas> areas_;
};

/// Follows every step, note and link of a block into the blocks around it. Throws piece_refused with the column where
/// a stand is missing.
[[nodiscard]] joined_block join_block(const path_world& world, std::shared_ptr<const block> facts);

} // namespace khaoz::worlddata::nav
