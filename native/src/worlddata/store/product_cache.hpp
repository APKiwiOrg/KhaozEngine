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
    };

    struct product_access;
    struct validation_scope;

    struct flight {
        explicit flight(const product_request& request);
        bool is_for(const product_request& request) const;
        std::shared_ptr<const cached_product> await() const;

        std::shared_ptr<const product_stamp> stamp;
        std::weak_ptr<const version::lineage> owner;
        std::optional<uint32_t> topology;
        uint64_t source_generation;
        validation_scope* handoff = nullptr;
        std::shared_ptr<flight> next;
        std::thread::id builder = std::this_thread::get_id();
        std::atomic<bool> ready{false};
        std::shared_ptr<const cached_product> result;
        std::exception_ptr failure;
    };

    struct flight_chain {
        flight_chain() = default;
        ~flight_chain();
        flight_chain(const flight_chain&) = delete;
        flight_chain& operator=(const flight_chain&) = delete;

        void push(std::shared_ptr<flight> work);
        void remove(const std::shared_ptr<flight>& work);
        static std::shared_ptr<flight> take(std::shared_ptr<flight>& link);

        std::shared_ptr<flight> first;
    };

    struct recorded_product {
        std::weak_ptr<const version::lineage> owner;
        std::weak_ptr<const product_stamp> stamp;
        std::weak_ptr<const cached_product> product;
    };

    struct product_history {
        input_list find_inputs(const product_request& request) const;
        product_access resolve(const validation_scope& validation, product_stamp stamp,
                               std::shared_ptr<const cached_product>& retired);
        std::shared_ptr<const cached_product> promote(const product_request& request,
                                                      const std::shared_ptr<const cached_product>& product);
        void record(const product_request& request, const std::shared_ptr<const cached_product>& product);

        std::vector<recorded_product> recorded;
        flight_chain flights;
        validation_scope* validating = nullptr;
        std::shared_ptr<const cached_product> latest;
        std::weak_ptr<const version::lineage> latest_owner;
        uint64_t latest_generation = 0;
        std::size_t readers = 0;
    };

    struct validation_scope {
        validation_scope(product_cache& owner, product_history& row, const product_request& query,
                         const std::shared_ptr<flight>& discovering);
        ~validation_scope();
        validation_scope(const validation_scope&) = delete;
        validation_scope& operator=(const validation_scope&) = delete;

        static validation_scope* using_inputs(validation_scope* first, const input_list& keys);
        void unlink(flight_chain& retired);

        product_cache& cache;
        product_history& history;
        const product_request& request;
        const std::shared_ptr<flight>& discovery;
        input_list inputs;
        std::shared_ptr<flight> joined;
        validation_scope* older = nullptr;
        validation_scope* newer = nullptr;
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

    template <class P, auto Scan = product_generation, class Inputs, class Builder,
              class Wait = decltype(&flight::await)>
    std::shared_ptr<const P> get_or_build(product_key key, const product_request& request, Inputs&& load_inputs,
                                          Builder&& builder, Wait&& wait = &flight::await) {
        const read_scope read(*this, {key, std::type_index(typeid(P))});
        const auto collect = [&] {
            return std::make_shared<const std::vector<block_key>>(std::invoke(std::forward<Inputs>(load_inputs)));
        };
        auto access = find_or_reserve<Scan>(*read.history, request);
        if (!access.hit && !access.work)
            access = find_or_reserve<Scan>(*read.history, request, collect());

        auto product = std::move(access.hit);
        if (access.builds) {
            const auto work = access.work;
            std::shared_ptr<const P> value;
            try {
                if (!work->stamp)
                    access = find_or_reserve<Scan>(*read.history, request, collect(), work);
                if (access.builds) {
                    value = std::invoke(std::forward<Builder>(builder), request.snapshot, work->stamp->generation);
                    if (value)
                        work->result = std::make_shared<const cached_product>(work->stamp, std::move(value));
                } else {
                    work->result = access.hit ? std::move(access.hit) : access.work->await();
                }
            } catch (...) {
                work->failure = std::current_exception();
            }
            complete(*read.history, request, work, access.builds);
            product = work->await();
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

    template <auto Scan>
    product_access find_or_reserve(product_history& history, const product_request& request, input_list inputs = {},
                                   const std::shared_ptr<flight>& discovery = {}) {
        validation_scope validation(*this, history, request, discovery);
        if (!request.topology)
            return resolve(validation, {std::move(inputs), request.topology, request.fixed_generation});

        auto access = begin_lazy(validation, std::move(inputs));
        if (!validation.inputs)
            return access;
        const auto generation = Scan(*validation.inputs, request.snapshot);
        return resolve(validation, {validation.inputs, request.topology, generation});
    }

    product_access begin_lazy(validation_scope& validation, input_list loaded_inputs);
    product_access resolve(validation_scope& validation, product_stamp stamp);
    void end_validation(validation_scope& validation);
    void complete(product_history& history, const product_request& request, const std::shared_ptr<flight>& work,
                  bool built);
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
