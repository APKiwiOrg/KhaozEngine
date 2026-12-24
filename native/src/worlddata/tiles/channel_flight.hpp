#pragma once

#include "../store/product_cache.hpp"
#include "abi/abi_guard.hpp"
#include "khaoz/khaoz_core.h"

#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <memory>
#include <mutex>

namespace khaoz::worlddata::tiles {

/// What one build gives to every reader that shares it.
struct flight_outcome {
    khaoz_status status = KHAOZ_ERROR_INTERNAL;
    std::shared_ptr<const void> product;
};

/// How far a reader has come that found no finished product.
enum class flight_step : std::uint8_t { missed, waiting, building };

/// The running builds of one cache. Readers of the same key and version share one.
class channel_flights {
  public:
    channel_flights() = default;
    channel_flights(const channel_flights&) = delete;
    channel_flights& operator=(const channel_flights&) = delete;

    /// Waits for the running build, or runs `build` for everybody who joins it. `build` gets the mark of a retire.
    template <class Build>
    [[nodiscard]] flight_outcome share(product_key key, const version& snapshot, const Build& build) {
        reach(flight_step::missed, key);
        flight own{key, &snapshot};
        waiter waiting;
        if (join_or_start(own, waiting)) {
            reach(flight_step::waiting, key);
            return waiting.receive();
        }
        flight_outcome built;
        built.status = abi::guard([&]() -> khaoz_status {
            const build_scope here(*this);
            built.product = build(own.retired);
            return KHAOZ_OK;
        });
        finish(own, built);
        return built;
    }

    /// Marks every running build of the key and lets nobody join it any more, then runs `detach` under the same lock.
    template <class Detach> [[nodiscard]] auto retire(product_key key, const Detach& detach) {
        const std::scoped_lock lock(mutex_);
        mark_retired(key);
        // It comes last, so a build has either stored its product before it or sees the mark.
        return detach();
    }

    /// Whether this thread is inside a build of these flights.
    [[nodiscard]] bool building_here() const noexcept;

    /// Tells the observer of this thread, if a test has set one.
    static void reach(flight_step step, const product_key& key) noexcept {
        if (observer_)
            observer_(step, key);
    }

  private:
    friend struct channel_flights_test_access;

    class waiter {
      public:
        [[nodiscard]] flight_outcome receive() noexcept;
        void deliver(const flight_outcome& outcome) noexcept;

        waiter* next = nullptr;

      private:
        std::mutex mutex_;
        std::condition_variable ready_;
        flight_outcome outcome_;
        bool delivered_ = false;
    };

    /// Lives on the stack of its builder.
    struct flight {
        product_key key;
        const version* snapshot;
        flight* next = nullptr;
        waiter* waiters = nullptr;
        std::atomic<bool> retired{false};
    };

    class build_scope {
      public:
        explicit build_scope(const channel_flights& owner) noexcept;
        ~build_scope();
        build_scope(const build_scope&) = delete;
        build_scope& operator=(const build_scope&) = delete;

        [[nodiscard]] static bool runs_for(const channel_flights& owner) noexcept;

      private:
        inline static thread_local const build_scope* innermost_ = nullptr;

        const channel_flights* owner_;
        const build_scope* outer_;
    };

    using observer = void (*)(flight_step step, const product_key& key) noexcept;
    inline static thread_local observer observer_ = nullptr;

    /// True when the caller waits for another build, false when its own flight has started.
    [[nodiscard]] bool join_or_start(flight& own, waiter& waiting) noexcept;
    void mark_retired(const product_key& key) noexcept;
    void finish(flight& own, const flight_outcome& built) noexcept;

    std::mutex mutex_;
    flight* first_ = nullptr;
};

} // namespace khaoz::worlddata::tiles
