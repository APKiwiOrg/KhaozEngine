#include "product_cache.hpp"

#include <algorithm>

namespace khaoz::worlddata {
namespace {

bool same_owner(const auto& reference, const auto& owner) noexcept {
    return !reference.owner_before(owner) && !owner.owner_before(reference);
}

} // namespace

uint64_t product_cache::product_request::generation(std::span<const block_key> keys) const {
    return topology ? product_generation(keys, snapshot) : fixed_generation;
}

std::shared_ptr<const product_cache::cached_product>
product_cache::product_history::find(const product_request& request, input_list& inputs) const {
    const auto matches = [&](const std::shared_ptr<const cached_product>& candidate) {
        if (!candidate || request.topology != candidate->topology ||
            (!request.topology && !std::ranges::equal(request.inputs, *candidate->inputs)))
            return false;
        if (!inputs)
            inputs = candidate->inputs;
        return candidate->generation == request.generation(*candidate->inputs);
    };

    const auto& owner = request.snapshot.owner_;
    if (same_owner(latest_owner, owner) && matches(latest))
        return latest;

    for (const auto& row : recorded) {
        if (!same_owner(row.owner, owner))
            continue;
        if (const auto product = row.product.lock(); product != latest && matches(product))
            return product;
    }
    return {};
}

std::shared_ptr<const product_cache::cached_product>
product_cache::product_history::promote(const product_request& request,
                                        const std::shared_ptr<const cached_product>& product) {
    const auto generation = request.snapshot.generation();
    const auto& owner = request.snapshot.owner_;
    if (latest && same_owner(latest_owner, owner) && latest_generation > generation)
        return {};

    latest_owner = owner;
    latest_generation = generation;
    return latest == product ? nullptr : std::exchange(latest, product);
}

void product_cache::product_history::record(const product_request& request,
                                            const std::shared_ptr<const cached_product>& product) {
    std::erase_if(recorded, [](const auto& row) { return row.product.expired(); });
    recorded.push_back({request.snapshot.owner_, product});
}

bool product_cache::bind_lineage(const version& snapshot) {
    std::scoped_lock lock(mutex_);
    if (same_owner(lineage_, std::weak_ptr<const version::lineage>{}))
        lineage_ = snapshot.owner_;
    return same_owner(lineage_, snapshot.owner_);
}

std::shared_ptr<product_cache::product_history> product_cache::acquire_history(const typed_key& key) {
    std::scoped_lock lock(mutex_);
    if (const auto found = products_.find(key); found != products_.end())
        return found->second;
    return products_.emplace(key, std::make_shared<product_history>()).first->second;
}

void product_cache::detach(const typed_key& key) {
    decltype(products_)::node_type retired;
    {
        std::scoped_lock lock(mutex_);
        retired = products_.extract(key);
    }
}

} // namespace khaoz::worlddata
