#pragma once

#include "version.hpp"

#include <atomic>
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

    struct family;
    struct directory {
        std::mutex mutex;
        std::map<std::pair<uint64_t, uint64_t>, std::weak_ptr<family>> families;
        uint64_t serials = 0;
    };

    struct record;
    using product_ptr = std::shared_ptr<const record>;
    struct flight : completion {
        product_ptr result;
    };

    struct family : completion {
        family(std::shared_ptr<directory> listing, const product_request& request);
        ~family();
        family(const family&) = delete;
        family& operator=(const family&) = delete;

        static uint64_t digest(const product_request& request);
        bool matches(const product_request& request) const;
        void forget(uint64_t generation);

        struct row {
            std::weak_ptr<const record> done;
            std::shared_ptr<flight> pending;
        };
        const std::shared_ptr<directory> home;
        const std::weak_ptr<const version::lineage> lineage;
        const std::optional<uint32_t> topology;
        std::vector<block_key> keys;
        std::pair<uint64_t, uint64_t> slot;
        std::map<uint64_t, row> rows;
    };

    struct record {
        std::shared_ptr<family> source;
        uint64_t generation;
        std::shared_ptr<const void> value;
        ~record();
    };

    struct grace {
        ~grace();
        product_ptr kept;
        std::shared_ptr<grace> next;
    };

    struct shelf {
        const std::shared_ptr<directory> index = std::make_shared<directory>();
        std::shared_ptr<grace> pins = std::make_shared<grace>();
        product_ptr latest;
        uint64_t latest_generation = 0;
        size_t readers = 0;
        bool retired = false;
    };

    struct reader {
        reader(product_cache& owner, typed_key id, const product_request& query);
        ~reader();
        reader(const reader&) = delete;
        reader& operator=(const reader&) = delete;

        bool newest();
        std::pair<std::shared_ptr<family>, bool> identify();
        void abandon(const family& source);
        std::pair<std::shared_ptr<flight>, bool> reserve(family& source, uint64_t generation);
        void publish(family& source, uint64_t generation, const std::shared_ptr<flight>& work,
                     std::shared_ptr<grace> next);

        template <class P, auto Scan, class Builder, class Wait>
        void resolve(const std::shared_ptr<family>& source, Builder&& builder, Wait& wait) {
            const uint64_t generation = Scan(source->keys, request.snapshot);
            const auto [work, builds] = reserve(*source, generation);
            candidate.reset();
            pins.reset();
            if (!work)
                return;
            if (builds) {
                std::shared_ptr<grace> next;
                try {
                    // The builder gets a copy so it cannot rewrite the stamp this flight is registered under.
                    auto stamp = generation;
                    std::shared_ptr<const P> value =
                        std::invoke(std::forward<Builder>(builder), request.snapshot, stamp);
                    if (value) {
                        auto pin = std::make_shared<grace>();
                        work->result = std::make_shared<const record>(source, generation, std::move(value));
                        next = std::move(pin);
                    }
                } catch (...) {
                    work->failure = std::current_exception();
                }
                publish(*source, generation, work, std::move(next));
            } else {
                wait();
            }
            work->await();
            settled = work->result;
        }

        product_cache& cache;
        typed_key key;
        const product_request& request;
        std::shared_ptr<shelf> history;
        std::shared_ptr<grace> pins;
        product_ptr candidate;
        uint64_t through = 0;
        product_ptr settled;
    };

    struct before_wait {
        void operator()() const noexcept {}
    };

    template <class P, auto Scan = product_generation, class Builder, class Wait = before_wait>
    std::shared_ptr<const P> read_explicit(product_key key, std::span<const block_key> keys, const version& snapshot,
                                           Builder&& builder, Wait wait = {}) {
        return get_or_build<P, Scan>(
            key, product_request{snapshot, keys, std::nullopt}, nullptr,
            [&](const version& source, uint64_t) { return std::invoke(std::forward<Builder>(builder), source); }, wait);
    }

    template <class P, auto Scan = product_generation, class Inputs, class Builder, class Wait = before_wait>
    std::shared_ptr<const P> get_or_build(product_key key, const product_request& request, Inputs&& load_inputs,
                                          Builder&& builder, Wait wait = {}) {
        reader call(*this, {key, std::type_index(typeid(P))}, request);
        if (!call.newest()) {
            const auto [source, discovers] = call.identify();
            if constexpr (!std::is_same_v<std::decay_t<Inputs>, std::nullptr_t>) {
                if (discovers) {
                    try {
                        source->keys = std::invoke(std::forward<Inputs>(load_inputs));
                    } catch (...) {
                        source->failure = std::current_exception();
                        call.abandon(*source);
                    }
                    source->signal();
                } else if (!source->ready.load(std::memory_order_acquire)) {
                    wait();
                }
                source->await();
            }
            call.template resolve<P, Scan>(source, std::forward<Builder>(builder), wait);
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
