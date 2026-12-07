#pragma once

#include "version.hpp"

#include <atomic>
#include <condition_variable>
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

    struct input_family;
    struct family_registration {
        explicit family_registration(const product_request& request);
        std::strong_ordering compare(const product_request& request) const;
        std::weak_ptr<const version::lineage> lineage;
        std::optional<uint32_t> topology;
        std::vector<block_key> explicit_keys;
        std::weak_ptr<input_family> current() const;
        void set_current(const std::shared_ptr<input_family>& family);

      private:
        mutable std::mutex mutex_;
        std::weak_ptr<input_family> current_;
    };

    struct cached_product;
    using product_ptr = std::shared_ptr<const cached_product>;
    struct input_family : completion {
        explicit input_family(std::shared_ptr<family_registration> entry) : registration(std::move(entry)) {}
        std::span<const block_key> keys() const;
        product_ptr find(uint64_t generation) const;
        void record(const product_ptr& result) const;
        void forget_expired(uint64_t generation) const;
        std::shared_ptr<family_registration> registration;
        std::vector<block_key> discovered;

      private:
        mutable std::mutex index_mutex_;
        mutable std::map<uint64_t, std::weak_ptr<const cached_product>> index_;
    };

    struct stamp {
        std::shared_ptr<const input_family> family;
        uint64_t generation;
        bool operator==(const stamp&) const = default;
    };

    struct cached_product {
        stamp identity;
        uint64_t built_from;
        std::shared_ptr<const void> value;
        ~cached_product();
    };

    struct flight : completion {
        explicit flight(stamp id) : identity(std::move(id)) {}
        stamp identity;
        product_ptr result;
    };

    using family_table = std::vector<std::shared_ptr<family_registration>>;
    struct participant;
    struct product_history {
        std::shared_ptr<const family_table> families;
        std::vector<std::shared_ptr<flight>> builds;
        participant* readers = nullptr;
        uint64_t admissions = 0;
        product_ptr latest;
        uint64_t latest_generation = 0;
    };

    struct offer {
        stamp identity;
        uint64_t through;
        std::weak_ptr<const cached_product> value;
    };

    struct participant {
        participant(product_cache& owner, typed_key id, const product_request& query);
        ~participant();
        participant(const participant&) = delete;
        participant& operator=(const participant&) = delete;

        std::pair<std::shared_ptr<input_family>, bool> inputs();
        product_ptr completed(const std::shared_ptr<input_family>& family);
        std::pair<std::shared_ptr<flight>, bool> resolve(stamp identity);
        bool publish(const std::shared_ptr<flight>& work);
        product_ptr promote(std::unique_lock<std::mutex>& lock, const product_ptr& result);
        template <auto Scan>
        void hand_off(std::unique_lock<std::mutex>& lock, const offer& proposed, uint64_t after = 0) {
            for (auto* peer = history->readers; peer && peer->admission > after; peer = peer->older) {
                if (!peer->selecting || peer->handoff ||
                    proposed.identity.generation > peer->request.snapshot.generation())
                    continue;
                ++peer->probes;
                lock.unlock();
                const auto& family = *proposed.identity.family;
                const bool eligible = family.registration->compare(peer->request) == 0 &&
                                      (peer->request.snapshot.generation() <= proposed.through ||
                                       Scan(family.keys(), peer->request.snapshot) == proposed.identity.generation);
                lock.lock();
                if (eligible && peer->selecting && !peer->handoff)
                    peer->handoff = proposed.value.lock();
                if (--peer->probes == 0)
                    cache.probes_done_.notify_all();
            }
        }
        template <class P, auto Scan, class Builder, class Wait>
        product_ptr build_or_join(const std::shared_ptr<input_family>& family, Builder&& builder, Wait& wait) {
            if (auto result = completed(family))
                return result;
            auto [work, builds] = resolve({family, Scan(family->keys(), request.snapshot)});
            if (!work)
                return take_hit();
            if (builds) {
                try {
                    std::shared_ptr<const P> value =
                        std::invoke(std::forward<Builder>(builder), request.snapshot, work->identity.generation);
                    if (value)
                        work->result = std::make_shared<const cached_product>(
                            work->identity, request.snapshot.generation(), std::move(value));
                } catch (...) {
                    work->failure = std::current_exception();
                }
                if (publish(work)) {
                    std::unique_lock lock(cache.mutex_);
                    hand_off<Scan>(lock, {work->identity, work->result->built_from, work->result});
                }
            } else {
                wait();
            }
            work->await();
            return work->result;
        }

        product_ptr take_hit();
        void retain(const product_ptr& result);

        product_cache& cache;
        typed_key key;
        const product_request& request;
        std::shared_ptr<product_history> history;
        participant* older = nullptr;
        participant* newer = nullptr;
        uint64_t admission = 0;
        product_ptr handoff;
        bool selecting = true;
        size_t probes = 0;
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
        participant read(*this, {key, std::type_index(typeid(P))}, request);
        auto product = read.take_hit();
        if (!product) {
            auto [family, discovers] = read.inputs();
            if constexpr (!std::is_same_v<std::decay_t<Inputs>, std::nullptr_t>) {
                if (discovers) {
                    try {
                        family->discovered = std::invoke(std::forward<Inputs>(load_inputs));
                    } catch (...) {
                        family->failure = std::current_exception();
                        family->registration->set_current({});
                    }
                    family->signal();
                } else if (!family->ready.load(std::memory_order_acquire)) {
                    wait();
                }
                family->await();
            }
            product = read.build_or_join<P, Scan>(family, std::forward<Builder>(builder), wait);
        }
        if (!product)
            return {};
        read.retain(product);
        const auto* value = static_cast<const P*>(product->value.get());
        return std::shared_ptr<const P>(std::move(product), value);
    }

    void detach(const typed_key& key);
    std::mutex mutex_;
    std::condition_variable probes_done_;
    std::map<typed_key, std::shared_ptr<product_history>> products_;
    std::weak_ptr<const version::lineage> lineage_;
};

} // namespace khaoz::worlddata
