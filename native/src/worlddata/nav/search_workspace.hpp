#pragma once

#include "block_reads.hpp"
#include "goal_cells.hpp"
#include "search_question.hpp"

#include <algorithm>
#include <type_traits>

namespace khaoz::worlddata::nav {

struct no_block_reads {};

using parent_index = uint32_t;
inline constexpr parent_index no_parent = std::numeric_limits<parent_index>::max();

struct search_member {
    node cell;
    khaoz_nav_vector feet;
};

/// The storage that the searches over one kind of ground use one after the other. A search touches patches of 16 by 16
/// cells as it reaches them.
template <class Ground> class basic_workspace {
  public:
    [[nodiscard]] std::size_t storage_bytes() const noexcept;

  private:
    template <class> friend class basic_search;
    static constexpr int patch_side = 16;
    static constexpr std::size_t patch_cells = std::size_t{patch_side} * patch_side;
    static constexpr uint32_t no_patch = std::numeric_limits<uint32_t>::max();
    enum class cell_phase : uint8_t { unseen, open, closed };

    struct patch {
        node origin{};
        std::size_t slot{};
        typename Ground::footing footing{};
        std::array<double, patch_cells> prices;
        std::array<parent_index, patch_cells> parents;
        std::array<incoming_edge, patch_cells> edges;
        std::array<cell_phase, patch_cells> states;
    };
    struct address {
        uint32_t patch, offset;
    };
    struct queue_entry {
        double priority;
        uint64_t order;
        address cell;
    };

    void reset() noexcept;
    void release_patches() noexcept { used_patches_ = 0; }
    [[nodiscard]] bool occupied(std::size_t slot) const noexcept;
    [[nodiscard]] address locate(const Ground& ground, node cell, uint32_t nearby = no_patch);
    /// The patch that begins at a cell. It is made when no step has reached it yet.
    [[nodiscard]] uint32_t patch_at(const Ground& ground, node origin);
    [[nodiscard]] node position(address cell) const noexcept;

    void push(address cell, double priority);
    void pop();
    [[nodiscard]] static bool comes_after(const queue_entry& first, const queue_entry& second) noexcept;
    [[nodiscard]] static std::size_t hash(node origin) noexcept;
    [[nodiscard]] std::size_t lookup(node origin) const noexcept;
    void grow_table();

    [[no_unique_address]] std::conditional_t<Ground::whole_map, no_block_reads, block_reads> reads_;
    std::vector<patch> patches_;
    std::vector<uint32_t> table_;
    uint32_t used_patches_{};
    std::vector<queue_entry> queue_;
    uint64_t sequence_{};
    std::vector<address> expanded_, chain_;
    std::vector<search_member> members_;
    std::vector<node> selected_;
    struct candidate_box {
        int32_t sheet;
        goal_box bounds;
    };
    std::vector<candidate_box> boxes_;
    std::vector<raw_waypoint> decoded_, route_;
};

template <class Ground> void basic_workspace<Ground>::reset() noexcept {
    release_patches();
    sequence_ = 0;
    queue_.clear();
    expanded_.clear();
    members_.clear();
    selected_.clear();
    boxes_.clear();
    chain_.clear();
    decoded_.clear();
    route_.clear();
}

template <class Ground> std::size_t basic_workspace<Ground>::hash(node origin) noexcept {
    return static_cast<std::size_t>(origin.x / patch_side) * 0x9e3779b1u ^
           static_cast<std::size_t>(origin.z / patch_side) * 0x85ebca77u ^
           static_cast<std::size_t>(origin.layer) * 0xc2b2ae3du;
}

template <class Ground> bool basic_workspace<Ground>::occupied(std::size_t slot) const noexcept {
    const auto index = table_[slot];
    // A recycled patch only owns the slot recorded for its current position.
    return index < used_patches_ && patches_[index].slot == slot;
}

template <class Ground> std::size_t basic_workspace<Ground>::lookup(node origin) const noexcept {
    const auto mask = table_.size() - 1;
    auto slot = hash(origin) & mask;
    while (occupied(slot) && patches_[table_[slot]].origin != origin)
        slot = (slot + 1) & mask;
    return slot;
}

template <class Ground> void basic_workspace<Ground>::grow_table() {
    table_.assign(std::max<std::size_t>(16, table_.size() * 2), no_patch);
    for (uint32_t i = 0; i < used_patches_; ++i) {
        const auto slot = lookup(patches_[i].origin);
        table_[slot] = i;
        patches_[i].slot = slot;
    }
}

// Nearly every step stays in its patch, so that case is small enough to run inside the loop over the neighbours.
template <class Ground>
typename basic_workspace<Ground>::address basic_workspace<Ground>::locate(const Ground& ground, node cell,
                                                                          uint32_t nearby) {
    // The columns of a path world run into negative numbers, and their patches start at the multiples below them.
    const auto x = static_cast<int>(static_cast<uint32_t>(cell.x) % patch_side);
    const auto z = static_cast<int>(static_cast<uint32_t>(cell.z) % patch_side);
    const node origin{cell.layer, cell.x - x, cell.z - z};
    const auto offset = static_cast<uint32_t>(z * patch_side + x);
    if (nearby != no_patch && patches_[nearby].origin == origin)
        return {nearby, offset};
    return {patch_at(ground, origin), offset};
}

template <class Ground> uint32_t basic_workspace<Ground>::patch_at(const Ground& ground, node origin) {
    if (table_.empty())
        grow_table();
    auto slot = lookup(origin);
    if (!occupied(slot)) {
        if (used_patches_ == table_.size() / 2) {
            grow_table();
            slot = lookup(origin);
        }
        if (used_patches_ == patches_.size())
            patches_.emplace_back();
        auto& patch = patches_[used_patches_];
        patch.origin = origin;
        patch.slot = slot;
        patch.footing = ground.footing_at(origin);
        patch.states.fill(cell_phase::unseen);
        table_[slot] = used_patches_++;
    }
    return table_[slot];
}

template <class Ground> node basic_workspace<Ground>::position(address cell) const noexcept {
    auto result = patches_[cell.patch].origin;
    result.x += static_cast<int>(cell.offset % patch_side);
    result.z += static_cast<int>(cell.offset / patch_side);
    return result;
}

template <class Ground>
bool basic_workspace<Ground>::comes_after(const queue_entry& first, const queue_entry& second) noexcept {
    return first.priority > second.priority || (first.priority == second.priority && first.order > second.order);
}

template <class Ground> void basic_workspace<Ground>::push(address cell, double priority) {
    queue_.push_back({priority, sequence_++, cell});
    std::push_heap(queue_.begin(), queue_.end(), comes_after);
}

template <class Ground> void basic_workspace<Ground>::pop() {
    std::pop_heap(queue_.begin(), queue_.end(), comes_after);
    queue_.pop_back();
}

template <class Ground> std::size_t basic_workspace<Ground>::storage_bytes() const noexcept {
    const auto block_storage = [&] {
        if constexpr (Ground::whole_map)
            return std::size_t{0};
        else
            return reads_.storage_bytes();
    }();
    return sizeof(*this) + block_storage + patches_.capacity() * sizeof(patch) + table_.capacity() * sizeof(uint32_t) +
           queue_.capacity() * sizeof(queue_entry) + (expanded_.capacity() + chain_.capacity()) * sizeof(address) +
           members_.capacity() * sizeof(search_member) + selected_.capacity() * sizeof(node) +
           boxes_.capacity() * sizeof(candidate_box) + (decoded_.capacity() + route_.capacity()) * sizeof(raw_waypoint);
}

} // namespace khaoz::worlddata::nav
