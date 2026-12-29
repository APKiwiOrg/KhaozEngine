#include "search_workspace.hpp"

#include <algorithm>

namespace khaoz::worlddata::nav {

void search_workspace::reset() noexcept {
    release_blocks();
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

std::size_t search_workspace::hash(node origin) noexcept {
    return static_cast<std::size_t>(origin.x / block_side) * 0x9e3779b1u ^
           static_cast<std::size_t>(origin.z / block_side) * 0x85ebca77u ^
           static_cast<std::size_t>(origin.layer) * 0xc2b2ae3du;
}

bool search_workspace::occupied(std::size_t slot) const noexcept {
    const auto index = table_[slot];
    // A recycled block only owns the slot recorded for its current position.
    return index < used_blocks_ && blocks_[index].slot == slot;
}

std::size_t search_workspace::lookup(node origin) const noexcept {
    const auto mask = table_.size() - 1;
    auto slot = hash(origin) & mask;
    while (occupied(slot) && blocks_[table_[slot]].origin != origin)
        slot = (slot + 1) & mask;
    return slot;
}

void search_workspace::grow_table() {
    table_.assign(std::max<std::size_t>(16, table_.size() * 2), no_block);
    for (std::size_t i = 0; i < used_blocks_; ++i) {
        const auto slot = lookup(blocks_[i].origin);
        table_[slot] = i;
        blocks_[i].slot = slot;
    }
}

search_workspace::address search_workspace::locate(const view& view, node cell, std::size_t nearby) {
    const int x = cell.x % block_side;
    const int z = cell.z % block_side;
    const node origin{cell.layer, cell.x - x, cell.z - z};
    const auto offset = static_cast<std::size_t>(z) * block_side + static_cast<std::size_t>(x);
    if (nearby != no_block && blocks_[nearby].origin == origin)
        return {nearby, offset};
    if (table_.empty())
        grow_table();
    auto slot = lookup(origin);
    if (!occupied(slot)) {
        if (used_blocks_ == table_.size() / 2) {
            grow_table();
            slot = lookup(origin);
        }
        if (used_blocks_ == blocks_.size())
            blocks_.emplace_back();
        auto& block = blocks_[used_blocks_];
        block.origin = origin;
        block.slot = slot;
        block.map_page = view.owner->layer_at(cell.layer)->page_at(cell.x, cell.z);
        block.refusals = block.map_page && view.areas != 0 ? view.refusals_at(*block.map_page) : page_exclusions{};
        block.states.fill(cell_phase::unseen);
        table_[slot] = used_blocks_++;
    }
    return {table_[slot], offset};
}

node search_workspace::position(address cell) const noexcept {
    auto result = blocks_[cell.block].origin;
    result.x += static_cast<int>(cell.offset % block_side);
    result.z += static_cast<int>(cell.offset / block_side);
    return result;
}

bool search_workspace::comes_after(const queue_entry& first, const queue_entry& second) noexcept {
    return first.priority > second.priority || (first.priority == second.priority && first.order > second.order);
}

void search_workspace::push(address cell, double priority) {
    queue_.push_back({priority, sequence_++, cell});
    std::push_heap(queue_.begin(), queue_.end(), comes_after);
}

search_workspace::address search_workspace::pop() {
    std::pop_heap(queue_.begin(), queue_.end(), comes_after);
    const auto cell = queue_.back().cell;
    queue_.pop_back();
    return cell;
}

std::size_t search_workspace::storage_bytes() const noexcept {
    return sizeof(*this) + blocks_.capacity() * sizeof(block) + table_.capacity() * sizeof(std::size_t) +
           queue_.capacity() * sizeof(queue_entry) + (expanded_.capacity() + chain_.capacity()) * sizeof(address) +
           members_.capacity() * sizeof(search_member) + selected_.capacity() * sizeof(node) +
           boxes_.capacity() * sizeof(candidate_box) + (decoded_.capacity() + route_.capacity()) * sizeof(raw_waypoint);
}

} // namespace khaoz::worlddata::nav
