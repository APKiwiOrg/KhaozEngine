#include "path_world_store.hpp"
#include "route_query.hpp"

#include <algorithm>

namespace khaoz::worlddata::nav {
namespace {

template <class Value> struct pin_allocator {
    using value_type = Value;
    std::shared_ptr<std::pmr::synchronized_pool_resource> pool;

    explicit pin_allocator(std::shared_ptr<std::pmr::synchronized_pool_resource> owned) : pool(std::move(owned)) {}
    template <class Other> pin_allocator(const pin_allocator<Other>& other) noexcept : pool(other.pool) {}

    Value* allocate(std::size_t count) {
        return static_cast<Value*>(pool->allocate(count * sizeof(Value), alignof(Value)));
    }
    void deallocate(Value* values, std::size_t count) noexcept {
        pool->deallocate(values, count * sizeof(Value), alignof(Value));
    }
    template <class Other> bool operator==(const pin_allocator<Other>& other) const noexcept {
        return pool == other.pool;
    }
};

} // namespace

world_hold::~world_hold() {
    if (!blocks_.empty()) {
        const block_retirement_scope defer(*stream_->budget_->retirement());
        blocks_.clear();
    }
}

void world_budget::record(const std::shared_ptr<world_hold>& held) {
    if (holds_.size() == holds_.capacity())
        std::erase_if(holds_, [](const auto& row) { return row.expired(); });
    if (held->order_ == 0)
        held->order_ = next_order_++;
    holds_.push_back(held);
}

bool path_world_store::change(std::span<const std::shared_ptr<const block>> put, std::span<const block_place> remove) {
    if (put.empty() && remove.empty())
        return true;
    const std::scoped_lock writer(writer_);
    const auto before = current();
    const auto next = before->with(put, remove, budget_->retirement());
    std::vector<block_lifetime> removed;
    removed.reserve(put.size() + remove.size());
    const auto note = [&](block_place place) {
        const auto* previous = before->stored(place);
        const auto* replacement = next->stored(place);
        if (previous && (!replacement || replacement->facts != previous->facts))
            removed.push_back({previous->facts, previous->since, next->generation()});
    };
    for (const auto place : remove)
        note(place);
    for (const auto& added : put)
        note(added->place());

    const std::scoped_lock server(budget_->mutex_);
    if (!budget_->admit(*this, *next, removed))
        return false;
#if defined(__cpp_lib_atomic_shared_ptr)
    current_.store(next, std::memory_order_release);
#else
    std::atomic_store_explicit(&current_, next, std::memory_order_release);
#endif
    return true;
}

world_view path_world_store::select(uint32_t body, uint32_t areas, const std::shared_ptr<route_query>& search,
                                    const world_view* previous) const {
    const std::scoped_lock server(budget_->mutex_);
    auto list = current();
    const bool same_question = previous && previous->stream.get() == this && previous->body == body &&
                               previous->areas == areas && previous->pin && !previous->pin->changed();
    if (same_question && previous->owner == list)
        return *previous;
    auto pin = std::allocate_shared<world_hold>(pin_allocator<world_hold>(budget_->pins_));
    pin->stream_ = shared_from_this();
    pin->kind_ = search ? hold_kind::search : hold_kind::reader;
    pin->body_ = body;
    pin->list_ = std::move(list);
    if (same_question)
        pin->order_ = previous->pin->order_;
    pin->search_ = search;
    budget_->record(pin);
    return {pin->list_, body, areas, nullptr, pin->stream_, pin};
}

std::shared_ptr<world_hold> path_world_store::keep_drop(const world_hold& route,
                                                        std::span<const block_place> places) const {
    if (route.stream_.get() != this || route.kind_ != hold_kind::route || places.empty() || places.size() > 2)
        return {};
    auto held = std::make_shared<world_hold>();
    held->kind_ = hold_kind::drop;
    held->stream_ = shared_from_this();
    for (const auto place : places) {
        const auto found = std::ranges::find(route.blocks_, place, [](const auto& facts) { return facts->place(); });
        if (found == route.blocks_.end() || std::ranges::find(held->blocks_, *found) != held->blocks_.end())
            return {};
        held->blocks_.push_back(*found);
    }
    const std::scoped_lock server(budget_->mutex_);
    budget_->record(held);
    return held;
}

bool path_world_store::route_is_current(const world_hold& route) const {
    const std::scoped_lock server(budget_->mutex_);
    const auto newest = current();
    return !route.changed() && std::ranges::all_of(route.blocks(), [&](const auto& facts) {
        const auto* now = newest->find(facts->place());
        return now && now->facts->source().hash == facts->source().hash;
    });
}

bool route_hold::newest() {
    const std::scoped_lock lock(mutex_);
    if (held_ && !held_->stream()->route_is_current(*held_))
        held_.reset();
    return held_ != nullptr;
}

std::shared_ptr<world_hold> route_hold::drop(std::span<const block_place> places) {
    const std::scoped_lock lock(mutex_);
    return held_ ? held_->stream()->keep_drop(*held_, places) : nullptr;
}

} // namespace khaoz::worlddata::nav
