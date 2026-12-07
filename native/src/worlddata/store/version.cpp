#include "version.hpp"

#include "product_cache.hpp"

#include <algorithm>
#include <mutex>

namespace khaoz::worlddata {

struct version::lineage {
    mutable std::mutex mutex;
    mutable std::vector<std::weak_ptr<const version>> versions;
};

std::shared_ptr<const version> version::initial() {
    auto snapshot = std::shared_ptr<const version>(new version(std::make_shared<const lineage>(), 0, {}));
    snapshot->owner_->versions.emplace_back(snapshot);
    return snapshot;
}

std::shared_ptr<const version> version::successor(uint64_t generation, std::vector<block_state> states) const {
    auto next = std::shared_ptr<version>(new version(owner_, generation, std::move(states)));
    std::scoped_lock lock(owner_->mutex);
    for (const auto& product : products_) {
        const auto& stamp = *product->stamp;
        if (product_generation(stamp.inputs, *next) == stamp.generation)
            next->products_.push_back(product);
    }
    std::erase_if(owner_->versions, [](const auto& snapshot) { return snapshot.expired(); });
    owner_->versions.emplace_back(next);
    return next;
}

void version::retain_product(const std::shared_ptr<const cached_product>& product,
                             std::vector<std::shared_ptr<const version>>& observed) const {
    std::scoped_lock lock(owner_->mutex);
    // The caller releases these references after unlocking both the lineage and the cache.
    observed.reserve(owner_->versions.size());
    for (const auto& weak : owner_->versions) {
        if (auto snapshot = weak.lock())
            observed.push_back(std::move(snapshot));
    }

    const auto& stamp = *product->stamp;
    const auto matching = std::partition(observed.begin(), observed.end(), [&](const auto& snapshot) {
        return product_generation(stamp.inputs, *snapshot) == stamp.generation;
    });
    auto retained = observed.begin();
    try {
        for (; retained != matching; ++retained)
            (*retained)->products_.push_back(product);
    } catch (...) {
        for (auto snapshot = observed.begin(); snapshot != retained; ++snapshot)
            (*snapshot)->products_.pop_back();
        throw;
    }
}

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
