#pragma once

#include "version.hpp"

#include <functional>
#include <map>
#include <mutex>
#include <typeindex>

namespace khaoz::worlddata {

using product_key = block_key;

uint64_t product_generation(std::span<const block_key> inputs, const version& snapshot);

struct product_stamp {
    std::vector<block_key> inputs;
    uint64_t generation;
};

struct cached_product {
    std::shared_ptr<const product_stamp> stamp;
    std::shared_ptr<const void> value;
};

class product_cache {
  public:
    // Build from the borrowed snapshot and return a product independent of version leases.
    template <class P, class Builder>
    std::shared_ptr<const P> get_or_build(product_key key, std::span<const block_key> inputs, const version& snapshot,
                                          Builder&& builder) {
        const product_request request{
            {key, std::type_index(typeid(P))}, inputs, snapshot, product_generation(inputs, snapshot)};
        auto product = find(request);
        if (!product) {
            std::shared_ptr<const P> value = std::invoke(std::forward<Builder>(builder), snapshot);
            product = remember(request, std::move(value));
        }

        const auto* value = static_cast<const P*>(product->value.get());
        // The returned alias keeps the weak history entry usable for the lifetime of the product handle.
        return std::shared_ptr<const P>(std::move(product), value);
    }

  private:
    using typed_key = std::pair<product_key, std::type_index>;

    struct product_request {
        typed_key key;
        std::span<const block_key> inputs;
        const version& snapshot;
        uint64_t generation;
    };

    struct recorded_product {
        std::weak_ptr<const version::lineage> owner;
        std::weak_ptr<const product_stamp> stamp;
        std::weak_ptr<const cached_product> product;
    };

    struct product_history {
        std::shared_ptr<const cached_product> find(const product_request& request) const;
        std::shared_ptr<const cached_product> promote(const product_request& request,
                                                      const std::shared_ptr<const cached_product>& product);

        std::vector<recorded_product> recorded;
        std::shared_ptr<const cached_product> latest;
        std::weak_ptr<const version::lineage> latest_owner;
        uint64_t latest_generation = 0;
    };

    std::shared_ptr<const cached_product> find(const product_request& request);
    std::shared_ptr<const cached_product> remember(const product_request& request, std::shared_ptr<const void> value);

    std::mutex mutex_;
    std::map<typed_key, product_history> products_;
};

} // namespace khaoz::worlddata
