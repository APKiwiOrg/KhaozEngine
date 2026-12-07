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

std::shared_ptr<const cached_product> product_cache::find(const product_request& request) {
    std::scoped_lock lock(mutex_);
    const auto bucket = products_.find(request.key);
    return bucket != products_.end() ? bucket->second.find(request) : nullptr;
}

std::shared_ptr<const cached_product> product_cache::remember(const product_request& request,
                                                              std::shared_ptr<const void> value) {
    const auto stamp = std::make_shared<const product_stamp>(std::vector(request.inputs.begin(), request.inputs.end()),
                                                             request.generation);
    auto candidate = std::make_shared<const cached_product>(stamp, std::move(value));
    std::vector<std::shared_ptr<const version>> observed;
    std::shared_ptr<const cached_product> retired;
    {
        std::scoped_lock lock(mutex_);
        auto& history = products_[request.key];
        if (auto existing = history.find(request))
            return existing;

        std::erase_if(history.recorded, [](const auto& row) { return row.product.expired(); });
        const auto& owner = request.snapshot.owner_;
        history.recorded.push_back({owner, stamp, candidate});
        try {
            request.snapshot.retain_product(candidate, observed);
        } catch (...) {
            history.recorded.pop_back();
            throw;
        }

        if (!history.latest || !same_owner(history.latest_owner, owner) ||
            history.latest->stamp->generation <= request.generation) {
            retired = std::exchange(history.latest, candidate);
            history.latest_owner = owner;
        }
    }
    return candidate;
}

} // namespace khaoz::worlddata
