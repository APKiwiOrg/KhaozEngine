#include "version.hpp"

#include <algorithm>

namespace khaoz::worlddata {

version::block_state::block_state(version_entry row, change_cause why, uint32_t flags) noexcept
    : entry(row), cause(why), candidates(flags) {
    if (entry.value)
        entry.value->retain();
}

version::block_state::block_state(const block_state& other) noexcept
    : block_state(other.entry, other.cause, other.candidates) {}

version::block_state::block_state(block_state&& other) noexcept
    : entry(other.entry), cause(other.cause), candidates(other.candidates) {
    other.entry.value = nullptr;
}

version::block_state& version::block_state::operator=(block_state other) noexcept {
    std::swap(entry, other.entry);
    std::swap(cause, other.cause);
    std::swap(candidates, other.candidates);
    return *this;
}

version::block_state::~block_state() {
    if (entry.value)
        entry.value->release();
}

version::version(std::shared_ptr<const lineage> owner, uint64_t generation, state_table states) noexcept
    : owner_(std::move(owner)), generation_(generation), states_(std::move(states)) {}

const block* version::find(block_key key) const {
    const auto* state = states_.find(key);
    return state ? state->entry.value : nullptr;
}

uint32_t version::candidates(block_key key) const {
    const auto* state = states_.find(key);
    return state ? state->candidates : 0;
}

uint64_t version::newest_change(block_key any) const {
    return states_.summary(kind_boundary(any, first_block_key), kind_boundary(any, last_block_key)).generation;
}

uint64_t product_generation(std::span<const block_key> inputs, const version& snapshot) {
    uint64_t generation = 0;
    for (const auto key : inputs)
        if (const auto* state = snapshot.states_.find(key))
            generation = std::max(generation, state->entry.generation);
    return generation;
}

} // namespace khaoz::worlddata
