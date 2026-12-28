#include "product_flight.hpp"

#include <utility>

namespace khaoz::worlddata {

product_flights::erased_outcome product_flights::waiter::receive() noexcept {
    std::unique_lock lock(mutex_);
    ready_.wait(lock, [&] { return delivered_; });
    return std::move(outcome_);
}

void product_flights::waiter::deliver(const erased_outcome& outcome) noexcept {
    const std::scoped_lock lock(mutex_);
    outcome_ = outcome;
    delivered_ = true;
    // Under the lock, because the waiting reader can end this object as soon as it is free.
    ready_.notify_one();
}

bool product_flights::join_or_start(flight& own, waiter& waiting) noexcept {
    const std::scoped_lock lock(mutex_);
    for (auto* running = first_; running; running = running->next)
        if (running->key == own.key && running->snapshot == own.snapshot) {
            waiting.next = std::exchange(running->waiters, &waiting);
            return true;
        }
    own.next = std::exchange(first_, &own);
    return false;
}

void product_flights::mark_retired(const typed_key& key) noexcept {
    auto** link = &first_;
    while (auto* running = *link) {
        if (running->key == key) {
            *link = running->next;
            running->retired.store(true, std::memory_order_relaxed);
        } else {
            link = &running->next;
        }
    }
}

void product_flights::finish(flight& own, const erased_outcome& built) noexcept {
    {
        // Also after a retire has unlinked the flight: only then has this thread seen every reader that joined.
        const std::scoped_lock lock(mutex_);
        auto** link = &first_;
        while (*link && *link != &own)
            link = &(*link)->next;
        if (*link)
            *link = own.next;
    }
    for (auto* waiting = own.waiters; waiting;) {
        auto* const next = waiting->next;
        waiting->deliver(built);
        waiting = next;
    }
}

} // namespace khaoz::worlddata
