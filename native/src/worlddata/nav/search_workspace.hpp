#pragma once

#include "goal_cells.hpp"

namespace khaoz::worlddata::nav {

enum class incoming_edge : uint8_t { walk, stair, hop, drop };
using parent_index = uint32_t;
inline constexpr parent_index no_parent = std::numeric_limits<parent_index>::max();

struct raw_waypoint {
    node cell;
    float x, z;
    incoming_edge incoming;
};

struct search_member {
    node cell;
    khaoz_nav_vector feet;
};

class search_workspace {
  public:
    [[nodiscard]] std::size_t storage_bytes() const noexcept;

  private:
    friend class ground_search;
    static constexpr int block_side = 16;
    static constexpr std::size_t block_cells = std::size_t{block_side} * block_side;
    static constexpr std::size_t no_block = std::numeric_limits<std::size_t>::max();
    enum class cell_phase : uint8_t { unseen, open, closed };

    struct block {
        node origin{};
        std::size_t slot{};
        const page* map_page{};
        page_exclusions refusals{};
        std::array<double, block_cells> prices;
        std::array<parent_index, block_cells> parents;
        std::array<incoming_edge, block_cells> edges;
        std::array<cell_phase, block_cells> states;
    };
    struct address {
        std::size_t block;
        std::size_t offset;
    };
    struct queue_entry {
        double priority;
        uint64_t order;
        address cell;
    };

    void reset() noexcept;
    void release_blocks() noexcept { used_blocks_ = 0; }
    [[nodiscard]] bool occupied(std::size_t slot) const noexcept;
    [[nodiscard]] address locate(const view& view, node cell, std::size_t nearby = no_block);
    [[nodiscard]] node position(address cell) const noexcept;

    void push(address cell, double priority);
    [[nodiscard]] address pop();
    [[nodiscard]] static bool comes_after(const queue_entry& first, const queue_entry& second) noexcept;
    [[nodiscard]] static std::size_t hash(node origin) noexcept;
    [[nodiscard]] std::size_t lookup(node origin) const noexcept;
    void grow_table();

    std::vector<block> blocks_;
    std::vector<std::size_t> table_;
    std::size_t used_blocks_{};
    std::vector<queue_entry> queue_;
    uint64_t sequence_{};
    std::vector<address> expanded_, chain_;
    std::vector<search_member> members_;
    std::vector<node> selected_;
    struct candidate_box {
        int32_t layer;
        goal_box bounds;
    };
    std::vector<candidate_box> boxes_;
    std::vector<raw_waypoint> decoded_, route_;
};

} // namespace khaoz::worlddata::nav
