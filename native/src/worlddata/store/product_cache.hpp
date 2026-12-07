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

    struct input_family : completion {
        explicit input_family(const product_request& request);
        bool matches(const product_request& request) const;
        std::weak_ptr<const version::lineage> lineage;
        std::optional<uint32_t> topology;
        std::vector<block_key> keys;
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
        bool matches_generation(const version& snapshot) const;
    };
    using product_ptr = std::shared_ptr<const cached_product>;

    struct flight : completion {
        explicit flight(stamp id) : identity(std::move(id)) {}
        stamp identity;
        product_ptr result;
    };

    struct record {
        explicit record(const product_ptr& result);
        bool possible(const product_request& request) const;
        std::weak_ptr<const input_family> family;
        std::weak_ptr<const version::lineage> lineage;
        std::optional<uint32_t> topology;
        size_t key_count;
        uint64_t generation;
        std::weak_ptr<const cached_product> product;
        product_ptr inspecting;
        size_t inspectors = 0;
    };
    struct catalog {
        explicit catalog(const std::shared_ptr<const catalog>& previous, const product_ptr& result);
        template <class Visit> void candidates(const product_request& request, Visit visit) const {
            const record* chosen = nullptr;
            for (const auto& row : rows) {
                if (row->possible(request) && (!chosen || chosen->family.owner_before(row->family))) {
                    chosen = row.get();
                    visit(*row);
                }
            }
        }
        std::vector<std::shared_ptr<record>> rows;
    };
    struct participant;
    struct product_history {
        std::map<uint64_t, std::weak_ptr<input_family>> families;
        uint64_t next_family = 0;
        std::shared_ptr<const catalog> recorded;
        std::vector<std::shared_ptr<flight>> builds;
        participant* readers = nullptr;
        product_ptr latest;
        uint64_t latest_generation = 0;
        product_ptr promote(const version& snapshot, const product_ptr& product);
    };

    struct participant {
        participant(product_cache& owner, typed_key id, const product_request& query);
        ~participant();
        participant(const participant&) = delete;
        participant& operator=(const participant&) = delete;

        std::pair<std::shared_ptr<input_family>, bool> inputs();
        void abandon(const std::shared_ptr<input_family>& family);
        std::pair<std::shared_ptr<flight>, bool> resolve(stamp identity);
        void publish(const std::shared_ptr<flight>& work);
        product_ptr take_hit();
        void retain(const product_ptr& result);

        product_cache& cache;
        typed_key key;
        const product_request& request;
        std::shared_ptr<product_history> history;
        participant* older = nullptr;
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
                        family->keys = std::invoke(std::forward<Inputs>(load_inputs));
                    } catch (...) {
                        family->failure = std::current_exception();
                        read.abandon(family);
                    }
                    family->signal();
                } else if (!family->ready.load(std::memory_order_acquire)) {
                    wait();
                }
                family->await();
            }
            auto [work, builds] = read.resolve({family, Scan(family->keys, request.snapshot)});
            if (work) {
                if (builds) {
                    try {
                        auto value =
                            std::invoke(std::forward<Builder>(builder), request.snapshot, work->identity.generation);
                        if (value)
                            work->result = std::make_shared<const cached_product>(
                                work->identity, request.snapshot.generation(), std::move(value));
                    } catch (...) {
                        work->failure = std::current_exception();
                    }
                    read.publish(work);
                } else {
                    wait();
                }
                work->await();
                product = work->result;
            } else {
                product = read.take_hit();
            }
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
