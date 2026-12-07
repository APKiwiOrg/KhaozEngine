#pragma once

#include "version.hpp"

#include <atomic>
#include <exception>
#include <functional>
#include <map>
#include <mutex>
#include <optional>
#include <thread>
#include <typeindex>

namespace khaoz::worlddata {

using product_key = block_key;

uint64_t product_generation(std::span<const block_key> inputs, const version& snapshot);

class product_dependency_cycle final : public std::exception {
  public:
    const char* what() const noexcept override { return "World product builders form a dependency cycle"; }
};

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
    friend struct product_cache_test_access;

    using typed_key = std::pair<product_key, std::type_index>;
    using input_list = std::shared_ptr<const std::vector<block_key>>;

    struct product_stamp {
        input_list inputs;
        std::optional<uint32_t> topology;
        uint64_t generation;
    };

    struct cached_product {
        std::shared_ptr<const product_stamp> stamp;
        std::shared_ptr<const void> value;
    };

    struct product_request {
        const version& snapshot;
        std::span<const block_key> inputs;
        std::optional<uint32_t> topology;
        uint64_t fixed_generation;

        uint64_t generation(std::span<const block_key> keys) const;
    };

    struct flight {
        std::shared_ptr<const cached_product> await() const;

        std::shared_ptr<const product_stamp> stamp;
        std::weak_ptr<const version::lineage> owner;
        std::thread::id builder = std::this_thread::get_id();
        std::atomic<bool> ready{false};
        std::shared_ptr<const cached_product> result;
        std::exception_ptr failure;
    };

    struct recorded_product {
        std::weak_ptr<const version::lineage> owner;
        std::weak_ptr<const product_stamp> stamp;
        std::weak_ptr<const cached_product> product;
    };

    struct product_history {
        std::shared_ptr<const cached_product> promote(const product_request& request,
                                                      const std::shared_ptr<const cached_product>& product);
        void record(const product_request& request, const std::shared_ptr<const cached_product>& product);

        std::vector<recorded_product> recorded;
        std::vector<std::shared_ptr<flight>> pending;
        std::shared_ptr<const cached_product> latest;
        std::weak_ptr<const version::lineage> latest_owner;
        uint64_t latest_generation = 0;
        std::size_t readers = 0;
    };

    struct read_scope {
        read_scope(product_cache& owner, typed_key id);
        ~read_scope();
        read_scope(const read_scope&) = delete;
        read_scope& operator=(const read_scope&) = delete;

        product_cache& cache;
        typed_key key;
        std::shared_ptr<product_history> history;
    };

    struct product_access {
        std::shared_ptr<const cached_product> hit;
        std::shared_ptr<flight> work;
        bool builds = false;
    };

    template <class P, class Inputs, class Builder, class Wait = decltype(&flight::await)>
    std::shared_ptr<const P> get_or_build(product_key key, const product_request& request, Inputs&& load_inputs,
                                          Builder&& builder, Wait&& wait = &flight::await) {
        const read_scope read(*this, {key, std::type_index(typeid(P))});
        input_list inputs;
        auto access = find_or_reserve(*read.history, request, inputs);
        if (!access.hit && !access.work) {
            inputs = std::make_shared<const std::vector<block_key>>(std::invoke(std::forward<Inputs>(load_inputs)));
            access = find_or_reserve(*read.history, request, inputs);
        }

        auto product = std::move(access.hit);
        if (access.builds) {
            std::shared_ptr<const P> value;
            try {
                value = std::invoke(std::forward<Builder>(builder), request.snapshot, access.work->stamp->generation);
                if (value)
                    access.work->result = std::make_shared<const cached_product>(access.work->stamp, std::move(value));
            } catch (...) {
                access.work->failure = std::current_exception();
            }
            complete(*read.history, request, access.work);
            product = access.work->await();
        } else if (access.work) {
            product = std::invoke(std::forward<Wait>(wait), *access.work);
            if (product)
                retain(*read.history, request, product);
        }

        if (!product)
            return {};
        const auto* value = static_cast<const P*>(product->value.get());
        // The alias keeps the cache's weak history usable while a caller holds the product.
        return std::shared_ptr<const P>(std::move(product), value);
    }

    product_access find_or_reserve(product_history& history, const product_request& request, input_list& inputs);
    void complete(product_history& history, const product_request& request, const std::shared_ptr<flight>& work);
    void retain(product_history& history, const product_request& request,
                const std::shared_ptr<const cached_product>& product);
    std::shared_ptr<product_history> acquire_history(const typed_key& key);
    void release_history(const typed_key& key, const std::shared_ptr<product_history>& history);
    void detach(const typed_key& key);

    std::mutex mutex_;
    std::map<typed_key, std::shared_ptr<product_history>> products_;
    std::weak_ptr<const version::lineage> lineage_;
};

} // namespace khaoz::worlddata
