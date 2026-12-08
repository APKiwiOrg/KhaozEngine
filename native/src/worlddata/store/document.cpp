#include "document.hpp"

#include <limits>

namespace khaoz::worlddata {

document::document() : current_(new version(std::make_shared<const version::lineage>(), 0, {})) {}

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

version_lease document::publish() {
    if (current_->generation() == std::numeric_limits<uint64_t>::max())
        throw std::overflow_error("World data generation exhausted");
    const auto generation = current_->generation() + 1;
    const auto& previous = current_->states_;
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
        if (draft.value || (known && old->entry.value))
            states.push_back({{key, draft.value.get(), generation}, draft.cause});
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

    version_lease published(next);
    {
        std::scoped_lock lock(head_mutex_);
        current_.swap(next);
    }
    drafts_.clear();
    return published;
}

version_lease document::lease_current() const {
    std::scoped_lock lock(head_mutex_);
    return version_lease(current_);
}

} // namespace khaoz::worlddata
