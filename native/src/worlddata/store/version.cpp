#include "version.hpp"

#include <algorithm>

namespace khaoz::worlddata {

version::version(std::shared_ptr<const lineage> owner, uint64_t generation, std::vector<block_state> states)
    : owner_(std::move(owner)), generation_(generation), states_(std::move(states)) {
    entries_.reserve(static_cast<size_t>(
        std::ranges::count_if(states_, [](const auto& state) { return state.entry.value != nullptr; })));
    for (const auto& state : states_) {
        if (state.entry.value)
            entries_.push_back(state.entry);
    }
    for (const auto& entry : entries_)
        entry.value->retain();
}

version::~version() {
    for (const auto& entry : entries_)
        entry.value->release();
}

const block* version::find(block_key key) const {
    const auto entry = std::ranges::lower_bound(entries_, key, {}, &version_entry::key);
    return entry != entries_.end() && entry->key == key ? entry->value : nullptr;
}

uint64_t version::newest_change(block_key any) const {
    const auto kind_of = [](const block_state& state) { return std::pair(state.entry.key.area, state.entry.key.kind); };
    uint64_t generation = 0;
    for (const auto& state : std::ranges::equal_range(states_, std::pair(any.area, any.kind), {}, kind_of))
        generation = std::max(generation, state.entry.generation);
    return generation;
}

uint64_t product_generation(std::span<const block_key> inputs, const version& snapshot) {
    uint64_t generation = 0;
    for (const auto key : inputs) {
        const auto state =
            std::ranges::lower_bound(snapshot.states_, key, {}, [](const auto& row) { return row.entry.key; });
        if (state != snapshot.states_.end() && state->entry.key == key)
            generation = std::max(generation, state->entry.generation);
    }
    return generation;
}

} // namespace khaoz::worlddata
