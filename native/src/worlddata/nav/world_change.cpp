#include "world_change.hpp"
#include "route_query.hpp"

namespace khaoz::worlddata::nav {

world_change::world_change(path_world_store& stream, std::span<const std::shared_ptr<const block>> put,
                           std::span<const block_place> remove)
    : stream_(stream), budget_(*stream.budget_), defer_(*budget_.retirement()),
      list_(stream.current()->with(put, remove, budget_.retirement())), counting_(budget_.counting_) {
    const auto before = stream.current();
    removed_.reserve(put.size() + remove.size());
    const auto note = [&](block_place place) {
        const auto* previous = before->stored(place);
        const auto* replacement = list_->stored(place);
        if (previous && (!replacement || replacement->facts != previous->facts))
            removed_.push_back({previous->facts, previous->since, list_->generation()});
    };
    for (const auto place : remove)
        note(place);
    for (const auto& added : put)
        note(added->place());
}

bool world_change::fits() {
    // Searches that begin during each count would hold a change up for ever.
    constexpr int most_counts = 8;
    if (counts_++ == most_counts) {
        ++budget_.waiting_changes_;
        return false;
    }
    budget_.take_arrivals();
    for (const auto& weak : budget_.holds_)
        if (const auto held = weak.lock(); held && held->changed())
            if (const auto search = held->search_.lock())
                search->try_evict_world(*held);

    tally_.emplace(budget_.holds_, next_list{&stream_, list_.get(), removed_});
    if (tally_->count().bytes > budget_.limit_) {
        tally_->request_releases(budget_.limit_);
        if (tally_->count().bytes > budget_.limit_) {
            ++budget_.waiting_changes_;
            return false;
        }
    }
    history_ = tally_->needed(stream_, stream_.history_);
    history_.insert(history_.end(), removed_.begin(), removed_.end());
    return true;
}

bool world_change::publish() {
    std::vector<std::shared_ptr<world_hold>> later;
    const std::scoped_lock server(budget_.mutex_);
    later.reserve(budget_.arrived_.size());
    for (const auto& weak : budget_.arrived_)
        if (auto held = weak.lock())
            later.push_back(std::move(held));
    if (!tally_ || !tally_->fits_with(later, budget_.limit_))
        return false;
    stream_.current_.exchange(list_);
    stream_.history_.swap(history_);
    return true;
}

} // namespace khaoz::worlddata::nav
