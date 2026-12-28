#include "document.hpp"

#include <limits>

namespace khaoz::worlddata {

document::document() : current_(new version(std::make_shared<const version::lineage>(), 0, {})) {
    current_->shown_.store(true, std::memory_order_relaxed);
}

change_cause document::combined_cause(change_cause first, change_cause second) noexcept {
    return first == change_cause::edit || second == change_cause::edit ? change_cause::edit : change_cause::residency;
}

void document::set_draft(block_key key, draft_owner value, change_cause cause) {
    auto [pending, inserted] = drafts_.try_emplace(key);
    auto& row = pending->second;
    row.cause = inserted ? cause : combined_cause(row.cause, cause);
    row.value = std::move(value);
}

void document::remove(block_key key, change_cause cause) { set_draft(key, {}, cause); }

uint64_t document::next_generation() const {
    if (last_generation_ == std::numeric_limits<uint64_t>::max())
        throw std::overflow_error("World data generation exhausted");
    return last_generation_ + 1;
}

version_lease document::prepare() {
    const auto generation = next_generation();
    const auto& previous = newest()->states_;
    std::vector<version::block_state> states;
    states.reserve(previous.size() + drafts_.size());

    auto old = previous.begin();
    auto pending = drafts_.begin();
    while (old != previous.end() || pending != drafts_.end()) {
        if (pending == drafts_.end() || (old != previous.end() && old->entry.key < pending->first)) {
            states.push_back(*old++);
            continue;
        }

        const auto& [key, draft] = *pending++;
        const bool known = old != previous.end() && old->entry.key == key;
        // Readers compare shown versions, so a change that only a prepared version has still counts.
        const bool unseen = known && old->entry.generation > current_->generation();
        const auto cause = unseen ? combined_cause(old->cause, draft.cause) : draft.cause;
        if (draft.value || (known && old->entry.value))
            states.push_back({{key, draft.value.get(), generation}, cause});
        else if (known)
            states.push_back(*old);
        if (known)
            ++old;
    }

    std::shared_ptr<const version> next(new version(current_->owner_, generation, std::move(states)));
    for (auto& [key, draft] : drafts_) {
        if (draft.value)
            draft.value->generation_ = generation;
    }

    last_generation_ = generation;
    prepared_ = std::move(next);
    drafts_.clear();
    return version_lease(prepared_);
}

void document::show_prepared() {
    prepared_->shown_.store(true, std::memory_order_relaxed);
    {
        std::scoped_lock lock(head_mutex_);
        current_.swap(prepared_);
    }
    // The version that was visible ends here, outside the lock.
    prepared_.reset();
}

bool document::publish(const version& prepared) {
    if (!drafts_.empty() || newest().get() != &prepared)
        return false;
    if (prepared_)
        show_prepared();
    return true;
}

version_lease document::publish() {
    if (hidden_version_waits())
        throw std::logic_error("Publishing a hidden version requires its version");
    prepare();
    show_prepared();
    return version_lease(current_);
}

void document::abandon() noexcept {
    drafts_.clear();
    prepared_.reset();
}

version_lease document::lease_current() const {
    std::scoped_lock lock(head_mutex_);
    return version_lease(current_);
}

version_lease document::lease_newest() const { return version_lease(newest()); }

} // namespace khaoz::worlddata
