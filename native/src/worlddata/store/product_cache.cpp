#include "product_cache.hpp"

#include <algorithm>

namespace khaoz::worlddata {
namespace {

bool same_owner(const auto& reference, const auto& owner) noexcept {
    return !reference.owner_before(owner) && !owner.owner_before(reference);
}

} // namespace

product_cache::input_list product_cache::product_history::borrow_inputs(uint32_t topology,
                                                                        const version& snapshot) const {
    const auto& owner = snapshot.owner_;
    if (latest && same_owner(latest_owner, owner) && latest->stamp->topology == topology)
        return latest->stamp->inputs;

    for (const auto& row : recorded) {
        if (same_owner(row.owner, owner))
            if (const auto stamp = row.stamp.lock(); stamp && stamp->topology == topology)
                return stamp->inputs;
    }
    return {};
}

std::shared_ptr<const cached_product> product_cache::product_history::find(const product_request& request) const {
    const auto matches = [&](const product_stamp& stamp) {
        if (stamp.generation != request.generation || stamp.topology != request.topology)
            return false;
        if (!stamp.inputs || !request.inputs)
            return !stamp.inputs && !request.inputs;
        return request.topology || std::ranges::equal(*stamp.inputs, *request.inputs);
    };

    const auto& owner = request.snapshot.owner_;
    if (latest && same_owner(latest_owner, owner) && matches(*latest->stamp))
        return latest;

    for (const auto& row : recorded) {
        if (!same_owner(row.owner, owner))
            continue;
        if (const auto stamp = row.stamp.lock(); stamp && matches(*stamp))
            if (auto product = row.product.lock())
                return product;
    }
    return {};
}

std::shared_ptr<const cached_product>
product_cache::product_history::promote(const product_request& request,
                                        const std::shared_ptr<const cached_product>& product) {
    // Only a shown version may push out what the visible one uses, or a check of the next one costs its readers.
    if (!request.snapshot.shown_.load(std::memory_order_relaxed))
        return {};

    const auto generation = request.snapshot.generation();
    const auto& owner = request.snapshot.owner_;
    if (latest && same_owner(latest_owner, owner) && latest_generation > generation)
        return {};

    latest_owner = owner;
    latest_generation = generation;
    return latest == product ? nullptr : std::exchange(latest, product);
}

bool product_cache::bind_lineage(const version& snapshot) {
    const std::scoped_lock lock(mutex_);
    if (same_owner(lineage_, std::weak_ptr<const version::lineage>{}))
        lineage_ = snapshot.owner_;
    return same_owner(lineage_, snapshot.owner_);
}

product_cache::input_list product_cache::borrow_inputs(const typed_key& key, uint32_t topology,
                                                       const version& snapshot) {
    const std::scoped_lock lock(mutex_);
    const auto bucket = products_.find(key);
    return bucket == products_.end() ? nullptr : bucket->second.borrow_inputs(topology, snapshot);
}

std::shared_ptr<const cached_product> product_cache::find(const product_request& request) {
    std::shared_ptr<const cached_product> product;
    std::shared_ptr<const cached_product> retired;
    {
        std::scoped_lock lock(mutex_);
        const auto bucket = products_.find(request.key);
        if (request.was_retired() || bucket == products_.end())
            return {};
        product = bucket->second.find(request);
        if (product)
            retired = bucket->second.promote(request, product);
    }
    return product;
}

std::shared_ptr<const cached_product> product_cache::remember(const product_request& request, input_list inputs,
                                                              std::shared_ptr<const void> value) {
    const auto stamp = std::make_shared<const product_stamp>(std::move(inputs), request.generation, request.topology);
    auto candidate = std::make_shared<const cached_product>(stamp, std::move(value));
    std::shared_ptr<const cached_product> product;
    std::shared_ptr<const cached_product> retired;
    {
        const std::scoped_lock lock(mutex_);
        if (request.was_retired())
            return candidate;

        const recorded_product row{request.snapshot.owner_, stamp, candidate};
        const auto bucket = products_.find(request.key);
        if (bucket == products_.end()) {
            product_history history;
            history.recorded.push_back(row);
            history.promote(request, candidate);
            products_.emplace(request.key, std::move(history));
            return candidate;
        }

        auto& history = bucket->second;
        product = history.find(request);
        if (!product) {
            std::erase_if(history.recorded, [](const auto& entry) { return entry.product.expired(); });
            history.recorded.push_back(row);
            product = std::move(candidate);
        }
        retired = history.promote(request, product);
    }
    return product;
}

} // namespace khaoz::worlddata
