#pragma once

#include "path_world_store.hpp"

#include <unordered_map>

namespace khaoz::worlddata::nav {

/// A list that a world is about to publish, and the blocks that leave with it.
struct next_list {
    const path_world_store* stream{};
    const path_world* list{};
    std::span<const block_lifetime> removed;
};

/// The old blocks that the holds of a budget keep, each counted once. Holds can come and go while it counts.
class old_block_tally {
  public:
    explicit old_block_tally(std::span<const std::weak_ptr<world_hold>> holds, const next_list& next = {});

    /// Counts what the holds keep that are still there.
    [[nodiscard]] old_block_counts count();
    /// Marks the oldest holds, searches before routes, until the others fit. A search that nobody runs lets go at once.
    void request_releases(uint64_t limit);
    /// Whether the last count fits together with holds that came after it, on the current lists or from other holds.
    [[nodiscard]] bool fits_with(std::span<const std::shared_ptr<world_hold>> later, uint64_t limit) const;
    /// Those lifetimes of a world's departed blocks that a list held at the last count overlaps.
    [[nodiscard]] std::vector<block_lifetime> needed(const path_world_store& stream,
                                                     std::span<const block_lifetime> history) const;

  private:
    struct source_charge {
        uint64_t bytes;
        uint32_t counted{};
    };
    struct block_charge {
        std::shared_ptr<const block> facts;
        uint64_t bytes;
        uint32_t source;
        uint32_t counted{};
    };
    /// The generations of one world that searches hold, ascending. All held lists have one row of numbers.
    struct held_lists {
        std::shared_ptr<const path_world_store> stream;
        std::shared_ptr<const path_world> current;
        const path_world* newest{};
        std::vector<uint64_t> generations;
        uint32_t first{};

        [[nodiscard]] uint32_t from(uint64_t generation) const noexcept;
    };
    /// A block that the held lists have from one number up to another.
    struct departed_block {
        uint32_t block, first, last;
    };
    struct member {
        std::weak_ptr<world_hold> hold;
        const held_lists* lists;
        uint64_t order, generation;
        uint32_t list, first_block, end_block;
        hold_kind kind;
        bool old, kept;
    };

    [[nodiscard]] held_lists& lists_of(const world_hold& held);
    [[nodiscard]] uint32_t number_of(const std::shared_ptr<const block>& facts);
    void add(const std::weak_ptr<world_hold>& weak);
    void number_lists();
    void add_departed(const held_lists& lists, std::span<const block_lifetime> history);
    void find_old_lists();
    [[nodiscard]] uint64_t kept_bytes(bool with_current);
    [[nodiscard]] uint64_t bytes_of(uint32_t block) noexcept;
    [[nodiscard]] bool counted(const block& facts) const noexcept;

    next_list next_;
    std::unordered_map<const path_world_store*, held_lists> worlds_;
    std::unordered_map<const block*, uint32_t> block_numbers_;
    std::unordered_map<const block_source*, uint32_t> source_numbers_;
    std::vector<block_charge> blocks_;
    std::vector<source_charge> sources_;
    std::vector<uint32_t> held_blocks_; ///< The old ones of each route and drop.
    std::vector<departed_block> departed_;
    std::vector<member> members_;
    /// For each number the first one from it on whose list is kept.
    std::vector<uint32_t> next_kept_;
    uint32_t list_count_{}, pass_{}, counted_blocks_{};
    uint64_t bytes_{}, bytes_with_current_{};
};

} // namespace khaoz::worlddata::nav
