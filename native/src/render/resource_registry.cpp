#include "resource_registry.hpp"

#include "gfx/error.hpp"

#include <algorithm>
#include <atomic>
#include <new>
#include <stdexcept>

namespace khaoz::render {
namespace {

constexpr uint32_t generation_bits = 32;

uint32_t next_generation() {
    // A generation belongs to one renderer slot across all registries, including ones that reuse an index.
    static std::atomic_uint64_t next{1};
    const auto value = next.fetch_add(1, std::memory_order_relaxed);
    if (value > UINT32_MAX)
        throw std::bad_alloc{};
    return static_cast<uint32_t>(value);
}

resource_token make_token(uint32_t generation, uint32_t index) noexcept {
    return (uint64_t{generation} << generation_bits) | index;
}

} // namespace

resource_token resource_registry::insert(gfx::object_kind kind, gfx::resource_owner&& owner) {
    if (owner.id_ == 0 || owner.device_.id() != device_.borrow().id())
        throw std::invalid_argument("The resource is not owned by this renderer's GPU device");

    const auto generation = next_generation();
    auto index = free_;
    if (index == UINT32_MAX) {
        if (slots_.size() == UINT32_MAX)
            throw std::bad_alloc{};
        index = static_cast<uint32_t>(slots_.size());
        slots_.emplace_back();
    } else {
        free_ = slots_[index].next_free;
    }

    auto& entry = slots_[index];
    entry.owner = std::move(owner);
    entry.kind = kind;
    entry.generation = generation;
    entry.retired = false;
    return make_token(generation, index);
}

const resource_registry::slot* resource_registry::find(resource_token token) const {
    const auto index = static_cast<uint32_t>(token);
    if (index >= slots_.size())
        return nullptr;
    const auto& entry = slots_[index];
    const auto generation = static_cast<uint32_t>(token >> generation_bits);
    return entry.owner.id_ != 0 && entry.generation == generation ? &entry : nullptr;
}

gfx::token resource_registry::lookup(resource_token token, gfx::object_kind kind) const {
    const auto* entry = find(token);
    return entry != nullptr && !entry->retired && entry->kind == kind ? entry->owner.id_ : 0;
}

void resource_registry::retire(std::span<const resource_token> resources, resource_token fence) {
    if (resources.empty() || lookup(fence, gfx::object_kind::fence) == 0)
        throw std::invalid_argument("Retirement needs resources and a live owned completion fence");

    std::vector<resource_token> ordered(resources.begin(), resources.end());
    std::ranges::sort(ordered);
    if (std::ranges::adjacent_find(ordered) != ordered.end())
        throw std::invalid_argument("Retirement contains a repeated resource");
    for (const auto token : ordered) {
        const auto* entry = find(token);
        if (entry == nullptr || entry->retired || token == fence)
            throw std::invalid_argument("Retirement contains an invalid renderer resource");
    }

    const auto& pending = retired_.emplace_back(std::move(ordered), fence);
    for (const auto token : pending.resources)
        slots_[static_cast<uint32_t>(token)].retired = true;
    slots_[static_cast<uint32_t>(fence)].retired = true;
}

void resource_registry::release(resource_token token) {
    if (find(token) == nullptr)
        return;
    const auto index = static_cast<uint32_t>(token);
    auto& entry = slots_[index];
    entry.owner.reset();
    entry.next_free = free_;
    free_ = index;
}

void resource_registry::collect() {
    for (auto group = retired_.begin(); group != retired_.end();) {
        const auto& fence = slots_[static_cast<uint32_t>(group->fence)];
        if (!device_.fence_signaled(gfx::fence_handle{fence.owner.id_})) {
            ++group;
            continue;
        }
        for (const auto token : group->resources)
            release(token);
        release(group->fence);
        group = retired_.erase(group);
    }
}

bool resource_registry::drain() {
    if (std::ranges::none_of(slots_, [](const slot& entry) { return entry.owner.id_ != 0; }))
        return true;
    try {
        if (!device_.drain())
            return false;
    } catch (const gfx::error& failure) {
        if (failure.refusal.reason == KHAOZ_GPU_REASON_STALE) {
            abandon();
            return true;
        }
        if (failure.refusal.reason != KHAOZ_GPU_REASON_DEVICE_LOST)
            throw;
    }

    for (uint32_t index = 0; index < slots_.size(); ++index)
        release(make_token(slots_[index].generation, index));
    retired_.clear();
    return true;
}

void resource_registry::abandon() noexcept {
    for (auto& entry : slots_)
        entry.owner.id_ = 0;
    slots_.clear();
    retired_.clear();
    free_ = UINT32_MAX;
}

} // namespace khaoz::render
