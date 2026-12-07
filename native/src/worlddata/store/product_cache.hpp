#pragma once

#include "version.hpp"

#include <functional>
#include <map>
#include <mutex>
#include <optional>
#include <typeindex>

namespace khaoz::worlddata {

using product_key = block_key;

uint64_t product_generation(std::span<const block_key> inputs, const version& snapshot);

class product_cache {
  public:
    // Builders borrow the snapshot and return a product independent of version leases.
    template <class P, class Builder>
    std::shared_ptr<const P> get_or_build(product_key key, std::span<const block_key> inputs, const version& snapshot,
                                          Builder&& builder) {
        const product_request request{snapshot, inputs, std::nullopt, product_generation(inputs, snapshot)};
        return get_or_build<P>(
            key, request, [&] { return std::vector(inputs.begin(), inputs.end()); },
            [&](const version& source, uint64_t) { return std::invoke(std::forward<Builder>(builder), source); });
    }

    // Within a key, type and lineage, a topology identifies one stable input list.
    template <class P, class Inputs, class Builder>
    std::shared_ptr<const P> get_or_build(product_key key, uint32_t topology, const version& snapshot,
                                          Inputs&& load_inputs, Builder&& builder) {
        return get_or_build<P>(key, product_request{snapshot, {}, topology, 0}, std::forward<Inputs>(load_inputs),
                               std::forward<Builder>(builder));
    }

    bool bind_lineage(const version& snapshot);
    template <class P> void retire(product_key key) { detach({key, std::type_index(typeid(P))}); }

  private:
    using typed_key = std::pair<product_key, std::type_index>;
    using input_list = std::shared_ptr<const std::vector<block_key>>;

    struct cached_product {
        input_list inputs;
        std::optional<uint32_t> topology;
        uint64_t generation;
        std::shared_ptr<const void> value;
    };

    struct product_request {
        const version& snapshot;
        std::span<const block_key> inputs;
        std::optional<uint32_t> topology;
        uint64_t fixed_generation;

        uint64_t generation(std::span<const block_key> keys) const;
    };

    struct recorded_product {
        std::weak_ptr<const version::lineage> owner;
        std::weak_ptr<const cached_product> product;
    };

    struct product_history {
        std::shared_ptr<const cached_product> find(const product_request& request, input_list& inputs) const;
        std::shared_ptr<const cached_product> promote(const product_request& request,
                                                      const std::shared_ptr<const cached_product>& product);
        void record(const product_request& request, const std::shared_ptr<const cached_product>& product);

        std::mutex mutex;
        std::vector<recorded_product> recorded;
        std::shared_ptr<const cached_product> latest;
        std::weak_ptr<const version::lineage> latest_owner;
        uint64_t latest_generation = 0;
    };

    template <class P, class Inputs, class Builder>
    std::shared_ptr<const P> get_or_build(product_key key, const product_request& request, Inputs&& load_inputs,
                                          Builder&& builder) {
        const auto history = acquire_history({key, std::type_index(typeid(P))});
        std::shared_ptr<const cached_product> product;
        std::shared_ptr<const cached_product> retired;
        {
            std::scoped_lock lock(history->mutex);
            input_list inputs;
            product = history->find(request, inputs);
            if (!product) {
                if (!inputs)
                    inputs =
                        std::make_shared<const std::vector<block_key>>(std::invoke(std::forward<Inputs>(load_inputs)));
                const auto generation = request.generation(*inputs);
                std::shared_ptr<const P> value =
                    std::invoke(std::forward<Builder>(builder), request.snapshot, generation);
                product = std::make_shared<const cached_product>(std::move(inputs), request.topology, generation,
                                                                 std::move(value));
                history->record(request, product);
            }
            retired = history->promote(request, product);
        }
        const auto* value = static_cast<const P*>(product->value.get());
        // The alias keeps the cache's weak history usable while a caller holds the product.
        return std::shared_ptr<const P>(std::move(product), value);
    }

    std::shared_ptr<product_history> acquire_history(const typed_key& key);
    void detach(const typed_key& key);

    std::mutex mutex_;
    std::map<typed_key, std::shared_ptr<product_history>> products_;
    std::weak_ptr<const version::lineage> lineage_;
};

} // namespace khaoz::worlddata
