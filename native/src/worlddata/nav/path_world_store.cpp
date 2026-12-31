#include "path_world_store.hpp"
#include "route_query.hpp"

#include <algorithm>
#include <functional>
#include <map>
#include <unordered_set>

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

bool old_for(const path_world& current, const block& facts) noexcept {
    const auto* now = current.stored(facts.place());
    return !now || now->facts.get() != &facts;
}

bool has_old(const path_world& current, const world_hold& held) noexcept {
    if (held.list()) {
        if (held.list().get() == &current)
            return false;
        return std::ranges::any_of(held.list()->blocks(),
                                   [&](const auto& row) { return old_for(current, *row.facts); });
    }
    return std::ranges::any_of(held.blocks(), [&](const auto& facts) { return old_for(current, *facts); });
}

} // namespace

old_block_counts world_budget::counts() {
    const std::scoped_lock lock(mutex_);
    std::erase_if(holds_, [](const auto& held) { return held.expired(); });
    return count(nullptr, nullptr);
}

void world_budget::record(const std::shared_ptr<world_hold>& held) {
    if (holds_.size() == holds_.capacity())
        std::erase_if(holds_, [](const auto& row) { return row.expired(); });
    if (held->order_ == 0)
        held->order_ = next_order_++;
    holds_.push_back(held);
}

old_block_counts world_budget::count(const path_world_store* edited, const path_world* next,
                                     bool after_requested_releases) const {
    old_block_counts total;
    total.waiting_changes = waiting_changes_;
    std::unordered_set<const block*> tallied;
    std::unordered_set<const block_source*> sources;
    using list_pair = std::pair<const path_world*, const path_world*>;
    const auto order = [](list_pair a, list_pair b) {
        const std::less<const path_world*> before;
        return a.first == b.first ? before(a.second, b.second) : before(a.first, b.first);
    };
    std::map<list_pair, bool, decltype(order)> counted_lists(order);
    for (const auto& weak : holds_) {
        const auto held = weak.lock();
        if (!held || (after_requested_releases && held->changed()))
            continue;
        const auto current = held->stream_->current();
        const auto& newest = held->stream_.get() == edited ? *next : *current;
        if (held->list_.get() == &newest)
            continue;
        bool old = false;
        const auto add = [&](const block& facts) {
            if (!old_for(newest, facts))
                return;
            old = true;
            if (tallied.insert(&facts).second) {
                ++total.blocks;
                total.bytes += facts.storage_bytes();
                const auto& source = facts.source();
                if (sources.insert(&source).second)
                    total.bytes += sizeof(source) + source.relied.capacity() * sizeof(relied_block) +
                                   source.bodies.capacity() * sizeof(body_identity);
            }
        };
        if (held->list_) {
            const auto [entry, first] = counted_lists.try_emplace(std::pair(held->list_.get(), &newest), false);
            if (first) {
                for (const auto& row : held->list_->blocks())
                    add(*row.facts);
                entry->second = old;
            } else {
                old = entry->second;
            }
        } else {
            for (const auto& facts : held->blocks_)
                add(*facts);
        }
        if (!old)
            continue;
        switch (held->kind_) {
        case hold_kind::reader:
            ++total.readers;
            break;
        case hold_kind::search:
            ++total.searches;
            break;
        case hold_kind::route:
            ++total.routes;
            break;
        case hold_kind::drop:
            ++total.drops;
            break;
        }
    }
    return total;
}

bool world_budget::admit(const path_world_store& stream, const path_world& next) {
    std::erase_if(holds_, [](const auto& held) { return held.expired(); });
    for (const auto& weak : holds_)
        if (const auto held = weak.lock(); held && held->kind_ == hold_kind::search && held->changed())
            if (const auto search = held->search_.lock())
                search->try_evict_world(*held);
    if (count(&stream, &next).bytes <= limit_)
        return true;
    using ordered_hold = std::pair<uint64_t, std::weak_ptr<world_hold>>;
    std::vector<ordered_hold> ordered;
    ordered.reserve(holds_.size());
    for (const auto& weak : holds_)
        if (const auto held = weak.lock())
            ordered.emplace_back(held->order_, weak);
    std::ranges::sort(ordered, {}, &ordered_hold::first);
    for (const auto kind : {hold_kind::search, hold_kind::route})
        for (const auto& row : ordered) {
            const auto held = row.second.lock();
            if (!held || held->kind_ != kind || held->changed())
                continue;
            const auto current = held->stream_->current();
            if (!has_old(held->stream_.get() == &stream ? next : *current, *held))
                continue;
            if (count(&stream, &next, true).bytes <= limit_)
                break;
            held->changed_.store(true, std::memory_order_seq_cst);
            if (kind == hold_kind::search)
                if (const auto search = held->search_.lock())
                    search->try_evict_world(*held);
        }
    if (count(&stream, &next).bytes <= limit_)
        return true;
    ++waiting_changes_;
    return false;
}

bool path_world_store::change(std::span<const std::shared_ptr<const block>> put, std::span<const block_place> remove) {
    if (put.empty() && remove.empty())
        return true;
    const std::scoped_lock writer(writer_);
    const auto before = current();
    const auto next = before->with(put, remove);
    const std::scoped_lock server(budget_->mutex_);
    if (!budget_->admit(*this, *next))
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
