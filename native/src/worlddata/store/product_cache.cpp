#include "product_cache.hpp"

#include <algorithm>

namespace khaoz::worlddata {
namespace {

bool same_owner(const auto& reference, const auto& owner) noexcept {
    return !reference.owner_before(owner) && !owner.owner_before(reference);
}

bool matches(const product_stamp& stamp, std::span<const block_key> inputs, uint64_t generation) {
    return stamp.generation == generation && std::ranges::equal(stamp.inputs, inputs);
}

} // namespace

std::shared_ptr<const cached_product> product_cache::product_history::find(const product_request& request) const {
    const auto& owner = request.snapshot.owner_;
    if (latest && same_owner(latest_owner, owner) && matches(*latest->stamp, request.inputs, request.generation))
        return latest;

    for (const auto& row : recorded) {
        if (!same_owner(row.owner, owner))
            continue;
        if (const auto stamp = row.stamp.lock(); stamp && matches(*stamp, request.inputs, request.generation))
            return row.product.lock();
    }
    return {};
}

std::shared_ptr<const cached_product>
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

std::shared_ptr<const cached_product> product_cache::find(const product_request& request) {
    std::shared_ptr<const cached_product> product;
    std::shared_ptr<const cached_product> retired;
    {
        std::scoped_lock lock(mutex_);
        const auto bucket = products_.find(request.key);
        if (bucket == products_.end())
            return {};
        product = bucket->second.find(request);
        if (product)
            retired = bucket->second.promote(request, product);
    }
    return product;
}

std::shared_ptr<const cached_product> product_cache::remember(const product_request& request,
                                                              std::shared_ptr<const void> value) {
    const auto stamp = std::make_shared<const product_stamp>(std::vector(request.inputs.begin(), request.inputs.end()),
                                                             request.generation);
    auto candidate = std::make_shared<const cached_product>(stamp, std::move(value));
    std::shared_ptr<const cached_product> product;
    std::shared_ptr<const cached_product> retired;
    {
        std::scoped_lock lock(mutex_);
        auto& history = products_[request.key];
        product = history.find(request);
        if (!product) {
            std::erase_if(history.recorded, [](const auto& row) { return row.product.expired(); });
            history.recorded.push_back({request.snapshot.owner_, stamp, candidate});
            product = std::move(candidate);
        }
        retired = history.promote(request, product);
    }
    return product;
}

} // namespace khaoz::worlddata
