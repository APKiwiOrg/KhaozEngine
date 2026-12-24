#pragma once

#include "version.hpp"

#include <atomic>
#include <functional>
#include <map>
#include <mutex>
#include <optional>
#include <typeindex>

namespace khaoz::worlddata {

using product_key = block_key;

uint64_t product_generation(std::span<const block_key> inputs, const version& snapshot);

/// A generation from the caller. Within a key, a type and a lineage it changes whenever the product does.
struct given_generation {
    uint64_t value;
};

struct product_stamp {
    // Null for a given generation.
    std::shared_ptr<const std::vector<block_key>> inputs;
    uint64_t generation;
    std::optional<uint32_t> topology;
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
        const product_request request{{key, std::type_index(typeid(P))},    inputs, snapshot,
                                      product_generation(inputs, snapshot), {},     nullptr};
        auto product = find(request);
        if (!product) {
            std::shared_ptr<const P> value = std::invoke(std::forward<Builder>(builder), snapshot);
            if (!value)
                return {};
            product = remember(request, std::make_shared<const std::vector<block_key>>(inputs.begin(), inputs.end()),
                               std::move(value));
        }
        return alias<P>(std::move(product));
    }

    // A topology identifies one stable input list within a key, type and lineage.
    template <class P, class Inputs, class Builder>
    std::shared_ptr<const P> get_or_build(product_key key, uint32_t topology, const version& snapshot,
                                          Inputs&& load_inputs, Builder&& builder,
                                          const std::atomic<bool>* retired = nullptr) {
        const typed_key typed{key, std::type_index(typeid(P))};
        auto inputs = borrow_inputs(typed, topology, snapshot);
        if (!inputs)
            inputs = std::make_shared<const std::vector<block_key>>(std::invoke(std::forward<Inputs>(load_inputs)));

        const product_request request{typed,    *inputs, snapshot, product_generation(*inputs, snapshot),
                                      topology, retired};
        auto product = find(request);
        if (!product) {
            std::shared_ptr<const P> value =
                std::invoke(std::forward<Builder>(builder), snapshot, uint64_t{request.generation});
            if (!value)
                return {};
            product = remember(request, std::move(inputs), std::move(value));
        }
        return alias<P>(std::move(product));
    }

    // Matches the generation alone, and only among products that were built with one.
    template <class P, class Builder>
    std::shared_ptr<const P> get_or_build(product_key key, given_generation generation, const version& snapshot,
                                          Builder&& builder, const std::atomic<bool>* retired = nullptr) {
        const product_request request{
            {key, std::type_index(typeid(P))}, std::nullopt, snapshot, generation.value, {}, retired};
        auto product = find(request);
        if (!product) {
            std::shared_ptr<const P> value =
                std::invoke(std::forward<Builder>(builder), snapshot, uint64_t{request.generation});
            if (!value)
                return {};
            product = remember(request, nullptr, std::move(value));
        }
        return alias<P>(std::move(product));
    }

    bool bind_lineage(const version& snapshot);

    // The caller can release the detached values after unlocking its own cache.
    template <class P> [[nodiscard]] auto detach(product_key key) {
        const std::scoped_lock lock(mutex_);
        return products_.extract({key, std::type_index(typeid(P))});
    }

  private:
    friend struct product_cache_test_access;

    using input_list = std::shared_ptr<const std::vector<block_key>>;
    using typed_key = std::pair<product_key, std::type_index>;

    struct product_request {
        typed_key key;
        std::optional<std::span<const block_key>> inputs;
        const version& snapshot;
        uint64_t generation;
        std::optional<uint32_t> topology;
        const std::atomic<bool>* retired;

        bool was_retired() const noexcept { return retired && retired->load(std::memory_order_relaxed); }
    };

    struct recorded_product {
        std::weak_ptr<const version::lineage> owner;
        std::weak_ptr<const product_stamp> stamp;
        std::weak_ptr<const cached_product> product;
    };

    struct product_history {
        input_list borrow_inputs(uint32_t topology, const version& snapshot) const;
        std::shared_ptr<const cached_product> find(const product_request& request) const;
        std::shared_ptr<const cached_product> promote(const product_request& request,
                                                      const std::shared_ptr<const cached_product>& product);

        std::vector<recorded_product> recorded;
        std::shared_ptr<const cached_product> latest;
        std::weak_ptr<const version::lineage> latest_owner;
        uint64_t latest_generation = 0;
    };

    template <class P> static std::shared_ptr<const P> alias(std::shared_ptr<const cached_product> product) {
        const auto* value = static_cast<const P*>(product->value.get());
        // The alias keeps the weak history usable while a caller holds the product.
        return std::shared_ptr<const P>(std::move(product), value);
    }

    input_list borrow_inputs(const typed_key& key, uint32_t topology, const version& snapshot);
    std::shared_ptr<const cached_product> find(const product_request& request);
    std::shared_ptr<const cached_product> remember(const product_request& request, input_list inputs,
                                                   std::shared_ptr<const void> value);

    std::mutex mutex_;
    std::map<typed_key, product_history> products_;
    std::weak_ptr<const version::lineage> lineage_;
};

} // namespace khaoz::worlddata
