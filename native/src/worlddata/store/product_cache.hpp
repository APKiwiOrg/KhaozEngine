#pragma once

#include "version.hpp"

#include <atomic>
#include <compare>
#include <exception>
#include <functional>
#include <map>
#include <mutex>
#include <optional>
#include <thread>
#include <type_traits>
#include <typeindex>
#include <vector>

namespace khaoz::worlddata {

using product_key = block_key;

uint64_t product_generation(std::span<const block_key> inputs, const version& snapshot);

class product_dependency_cycle final : public std::exception {
  public:
    const char* what() const noexcept override { return "World product builders form a dependency cycle"; }
};

class product_cache {
  public:
    template <class P, class Builder>
    std::shared_ptr<const P> get_or_build(product_key key, std::span<const block_key> inputs, const version& snapshot,
                                          Builder&& builder) {
        return read_explicit<P>(key, inputs, snapshot, std::forward<Builder>(builder));
    }

    template <class P, class Inputs, class Builder>
    std::shared_ptr<const P> get_or_build(product_key key, uint32_t topology, const version& snapshot,
                                          Inputs&& load_inputs, Builder&& builder) {
        return get_or_build<P>(key, product_request{snapshot, {}, topology}, std::forward<Inputs>(load_inputs),
                               std::forward<Builder>(builder));
    }

    bool bind_lineage(const version& snapshot);
    template <class P> void retire(product_key key) { detach({key, std::type_index(typeid(P))}); }

  private:
    friend struct product_cache_test_access;
    using typed_key = std::pair<product_key, std::type_index>;
    struct product_request {
        const version& snapshot;
        std::span<const block_key> inputs;
        std::optional<uint32_t> topology;
    };

    struct completion {
        void await() const;
        void signal();
        std::thread::id owner = std::this_thread::get_id();
        std::atomic<bool> ready{false};
        std::exception_ptr failure;
    };

    struct signature {
        std::strong_ordering compare(const signature& other) const noexcept;
        bool operator<(const signature& other) const noexcept { return compare(other) < 0; }
        std::weak_ptr<const version::lineage> lineage;
        std::optional<uint32_t> topology;
        uint64_t digest;
    };

    struct family;
    struct directory {
        std::mutex mutex;
        std::map<signature, std::weak_ptr<family>> families;
    };

    struct record;
    using product_ptr = std::shared_ptr<const record>;
    struct flight : completion {
        product_ptr result;
    };

    struct family : completion {
        family(std::shared_ptr<directory> listing, signature id, std::span<const block_key> inputs);
        ~family();
        family(const family&) = delete;
        family& operator=(const family&) = delete;

        static uint64_t digest(const product_request& request);
        void forget(uint64_t generation);

        struct row {
            std::weak_ptr<const record> done;
            std::shared_ptr<flight> pending;
        };
        const std::shared_ptr<directory> home;
        const signature who;
        std::vector<block_key> keys;
        std::map<uint64_t, row> rows;
    };

    struct record {
        std::shared_ptr<family> source;
        uint64_t generation;
        std::shared_ptr<const void> value;
        ~record();
    };

    struct reader;
    struct shelf {
        const std::shared_ptr<directory> index = std::make_shared<directory>();
        product_ptr latest;
        uint64_t latest_generation = 0;
        reader* validators = nullptr;
        bool retired = false;
        size_t readers = 0;
        bool published = false;
    };

    struct reader {
        reader(product_cache& owner, typed_key id, const product_request& query, uint64_t hash);
        ~reader();
        reader(const reader&) = delete;
        reader& operator=(const reader&) = delete;

        bool identify();
        void abandon();
        bool newest();
        std::pair<std::shared_ptr<flight>, bool> reserve(uint64_t generation);
        void publish(uint64_t generation, const std::shared_ptr<flight>& work);
        bool wants(const record& result) const;
        void delist();

        template <class P, auto Scan, class Builder, class Wait> void resolve(Builder&& builder, Wait& wait) {
            const uint64_t generation = Scan(source->keys, request.snapshot);
            const auto [work, builds] = reserve(generation);
            slot.reset();
            if (!work)
                return;
            if (builds) {
                try {
                    // The builder gets a copy so it cannot rewrite the stamp this flight is registered under.
                    auto stamp = generation;
                    std::shared_ptr<const P> value =
                        std::invoke(std::forward<Builder>(builder), request.snapshot, stamp);
                    if (value)
                        work->result = std::make_shared<const record>(source, generation, std::move(value));
                } catch (...) {
                    work->failure = std::current_exception();
                }
                publish(generation, work);
            } else {
                wait();
            }
            work->await();
            settled = work->result;
        }

        product_cache& cache;
        const typed_key key;
        const product_request& request;
        const signature who;
        const uint64_t limit;
        std::shared_ptr<shelf> history;
        std::shared_ptr<family> source;
        product_ptr candidate;
        product_ptr slot;
        product_ptr settled;
        reader* older = nullptr;
        reader* newer = nullptr;
        bool listed = false;
    };

    struct before_wait {
        void operator()() const noexcept {}
    };

    template <class P, auto Scan = product_generation, auto Digest = &family::digest, class Builder,
              class Wait = before_wait>
    std::shared_ptr<const P> read_explicit(product_key key, std::span<const block_key> keys, const version& snapshot,
                                           Builder&& builder, Wait wait = {}) {
        return get_or_build<P, Scan, Digest>(
            key, product_request{snapshot, keys, std::nullopt}, nullptr,
            [&](const version& origin, uint64_t) { return std::invoke(std::forward<Builder>(builder), origin); }, wait);
    }

    template <class P, auto Scan = product_generation, auto Digest = &family::digest, class Inputs, class Builder,
              class Wait = before_wait>
    std::shared_ptr<const P> get_or_build(product_key key, const product_request& request, Inputs&& load_inputs,
                                          Builder&& builder, Wait wait = {}) {
        reader call(*this, {key, std::type_index(typeid(P))}, request, Digest(request));
        const bool discovers = call.identify();
        if (!call.source) {
            // Another ordered list on this key has the same digest, so this one is built without sharing.
            auto stamp = Scan(request.inputs, request.snapshot);
            return std::invoke(std::forward<Builder>(builder), request.snapshot, stamp);
        }
        if (!call.newest()) {
            if constexpr (!std::is_same_v<std::decay_t<Inputs>, std::nullptr_t>) {
                if (discovers) {
                    try {
                        call.source->keys = std::invoke(std::forward<Inputs>(load_inputs));
                    } catch (...) {
                        call.source->failure = std::current_exception();
                        call.abandon();
                    }
                    call.source->signal();
                } else if (!call.source->ready.load(std::memory_order_acquire)) {
                    wait();
                }
                call.source->await();
            }
            call.template resolve<P, Scan>(std::forward<Builder>(builder), wait);
        }
        const auto& product = call.settled;
        if (!product)
            return {};
        return std::shared_ptr<const P>(product, static_cast<const P*>(product->value.get()));
    }

    void detach(const typed_key& key);
    std::mutex mutex_;
    std::map<typed_key, std::shared_ptr<shelf>> products_;
    std::weak_ptr<const version::lineage> lineage_;
};

} // namespace khaoz::worlddata
