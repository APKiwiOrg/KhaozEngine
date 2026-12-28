#pragma once

#include "abi/abi_guard.hpp"
#include "khaoz/khaoz_core.h"
#include "product_cache.hpp"

#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <memory>
#include <mutex>
#include <typeindex>
#include <utility>

namespace khaoz::worlddata {

/// What one build gives to every reader that shares it.
template <class P> struct flight_outcome {
    khaoz_status status = KHAOZ_ERROR_INTERNAL;
    std::shared_ptr<const P> product;
};

/// How far a reader has come that found no finished product.
enum class flight_step : std::uint8_t { missed, waiting, building };

/// The running builds of one cache. Readers of the same key, product type and version share one.
class product_flights {
  public:
    product_flights() = default;
    product_flights(const product_flights&) = delete;
    product_flights& operator=(const product_flights&) = delete;

    /// Waits for the running build, or runs `build` for everybody who joins it. `build` gets the mark of a retire.
    template <class P, class Build>
    [[nodiscard]] flight_outcome<P> share(product_key key, const version& snapshot, const Build& build) {
        reach(flight_step::missed, key);
        flight own{{key, std::type_index(typeid(P))}, &snapshot};
        waiter waiting;
        if (join_or_start(own, waiting)) {
            reach(flight_step::waiting, key);
            return typed<P>(waiting.receive());
        }
        erased_outcome built;
        built.status = abi::guard([&]() -> khaoz_status {
            const build_scope here;
            std::shared_ptr<const P> product = build(own.retired);
            built.product = std::move(product);
            return KHAOZ_OK;
        });
        finish(own, built);
        return typed<P>(std::move(built));
    }

    /// Marks every running build of the key and type, lets nobody join it any more, then runs `detach` under that lock.
    template <class P, class Detach> [[nodiscard]] auto retire(product_key key, const Detach& detach) {
        const std::scoped_lock lock(mutex_);
        mark_retired({key, std::type_index(typeid(P))});
        // It comes last, so a build has either stored its product before it or sees the mark.
        return detach();
    }

    /// Whether this thread is inside a build of any cache.
    [[nodiscard]] static bool building_here() noexcept { return building_; }

    /// Tells the observer of this thread, if a test has set one.
    static void reach(flight_step step, const product_key& key) noexcept {
        if (observer_)
            observer_(step, key);
    }

  private:
    friend struct product_flights_test_access;

    using typed_key = std::pair<product_key, std::type_index>;
    /// What passes between the threads. The key of the flight says which type the product has.
    using erased_outcome = flight_outcome<void>;

    template <class P> static flight_outcome<P> typed(erased_outcome outcome) noexcept {
        return {outcome.status, std::static_pointer_cast<const P>(std::move(outcome.product))};
    }

    class waiter {
      public:
        [[nodiscard]] erased_outcome receive() noexcept;
        void deliver(const erased_outcome& outcome) noexcept;

        waiter* next = nullptr;

      private:
        std::mutex mutex_;
        std::condition_variable ready_;
        erased_outcome outcome_;
        bool delivered_ = false;
    };

    /// Lives on the stack of its builder.
    struct flight {
        typed_key key;
        const version* snapshot;
        flight* next = nullptr;
        waiter* waiters = nullptr;
        std::atomic<bool> retired{false};
    };

    class build_scope {
      public:
        build_scope() noexcept : outer_(std::exchange(building_, true)) {}
        ~build_scope() { building_ = outer_; }
        build_scope(const build_scope&) = delete;
        build_scope& operator=(const build_scope&) = delete;

      private:
        bool outer_;
    };
    inline static thread_local bool building_ = false;

    using observer = void (*)(flight_step step, const product_key& key) noexcept;
    inline static thread_local observer observer_ = nullptr;

    /// True when the caller waits for another build, false when its own flight has started.
    [[nodiscard]] bool join_or_start(flight& own, waiter& waiting) noexcept;
    void mark_retired(const typed_key& key) noexcept;
    void finish(flight& own, const erased_outcome& built) noexcept;

    std::mutex mutex_;
    flight* first_ = nullptr;
};

} // namespace khaoz::worlddata
