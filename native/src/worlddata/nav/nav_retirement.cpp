#include "nav_retirement.hpp"

#include <utility>

namespace khaoz::worlddata::nav {
namespace {
constinit thread_local nav_retirement* block_queue{};
}

nav_retirement::~nav_retirement() { drain(); }

void nav_retirement::put(retired_nav* object, uint64_t bytes) noexcept {
    object->bytes = bytes;
    bytes_.fetch_add(bytes, std::memory_order_relaxed);
    auto* head = pending_.load(std::memory_order_relaxed);
    do {
        object->next = head;
    } while (!pending_.compare_exchange_weak(head, object, std::memory_order_release, std::memory_order_relaxed));
}

void nav_retirement::drain() noexcept {
    uint64_t drained = 0;
    auto* object = pending_.exchange(nullptr, std::memory_order_acquire);
    while (object) {
        auto* next_object = object->next;
        drained += object->bytes;
        object->destroy(object);
        object = next_object;
    }
    bytes_.fetch_sub(drained, std::memory_order_relaxed);
}

block_retirement_scope::block_retirement_scope(nav_retirement& queue) noexcept
    : previous_(std::exchange(block_queue, &queue)) {}

block_retirement_scope::~block_retirement_scope() { block_queue = previous_; }

nav_retirement* block_retirement_scope::current() noexcept { return block_queue; }

} // namespace khaoz::worlddata::nav
