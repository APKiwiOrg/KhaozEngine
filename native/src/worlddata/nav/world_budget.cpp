#include "old_block_tally.hpp"

#include <algorithm>
#include <iterator>

namespace khaoz::worlddata::nav {
namespace {

void drop_ended(std::vector<std::weak_ptr<world_hold>>& holds) {
    std::erase_if(holds, [](const auto& held) { return held.expired(); });
}

} // namespace

void world_budget::record(const std::shared_ptr<world_hold>& held) {
    if (arrived_.size() == arrived_.capacity()) {
        drop_ended(arrived_);
        arrived_.reserve(2 * arrived_.size() + 1);
    }
    if (held->order_ == 0)
        held->order_ = next_order_++;
    arrived_.push_back(held);
}

void world_budget::take_arrivals() {
    {
        const std::scoped_lock server(mutex_);
        taken_.swap(arrived_);
    }
    drop_ended(holds_);
    std::ranges::move(taken_, std::back_inserter(holds_));
    taken_.clear();
}

old_block_counts world_budget::counts() {
    const block_retirement_scope defer(*retirement_);
    const std::scoped_lock counting(counting_);
    take_arrivals();
    auto total = old_block_tally(holds_).count();
    total.waiting_changes = waiting_changes_;
    total.deferred_bytes = retirement_->bytes();
    return total;
}

} // namespace khaoz::worlddata::nav
