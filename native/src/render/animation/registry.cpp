#include "registry.hpp"

#include <limits>
#include <utility>

namespace khaoz::render::animation {
namespace {

// kind in the top byte, then 32 bits of generation, then the slot index plus one in 24 bits.
constexpr uint32_t index_bits = 24;
constexpr uint64_t index_mask = (uint64_t{1} << index_bits) - 1U;
constexpr uint32_t kind_shift = 56;

constexpr khaoz_animation_token compose(token_kind kind, uint32_t generation, uint32_t index) noexcept {
    return (static_cast<uint64_t>(kind) << kind_shift) | (static_cast<uint64_t>(generation) << index_bits) |
           (uint64_t{index} + 1U);
}

} // namespace

registry& registry::shared() noexcept {
    static registry instance;
    return instance;
}

registry::slot& registry::resolve(khaoz_animation_token token, where at) {
    const uint64_t index = (token & index_mask) - 1U;
    const auto generation = static_cast<uint32_t>(token >> index_bits);
    if (token != 0 && index < slots_.size()) {
        slot& entry = slots_[static_cast<size_t>(index)];
        if (entry.object != nullptr && entry.generation == generation &&
            (token >> kind_shift) == static_cast<uint64_t>(entry.kind))
            return entry;
    }
    refuse(KHAOZ_ANIMATION_REASON_STALE_TOKEN, at, {0, 0, token}, "An animation token names nothing live",
           KHAOZ_ERROR_STALE_HANDLE);
}

khaoz_animation_token registry::insert(token_kind kind, std::shared_ptr<void> object) {
    const std::lock_guard lock(mutex_);
    uint32_t index{};
    if (!free_.empty()) {
        index = free_.back();
        free_.pop_back();
    } else {
        if (slots_.size() >= index_mask)
            refuse(KHAOZ_ANIMATION_REASON_HOST_ALLOCATION, {}, {index_mask, slots_.size()},
                   "No animation token is left", KHAOZ_ERROR_OUT_OF_MEMORY);
        // A release must not allocate, so the free list has room for every slot before a slot exists.
        free_.reserve(slots_.size() + 1U);
        index = static_cast<uint32_t>(slots_.size());
        slots_.emplace_back();
    }
    slot& entry = slots_[index];
    entry.object = std::move(object);
    entry.kind = kind;
    return compose(kind, entry.generation, index);
}

void registry::replace(khaoz_animation_token token, token_kind kind, std::shared_ptr<void> object, where at) {
    std::shared_ptr<void> previous;
    const std::lock_guard lock(mutex_);
    slot& entry = resolve(token, at);
    if (entry.kind != kind)
        refuse(KHAOZ_ANIMATION_REASON_WRONG_KIND, at,
               {static_cast<uint64_t>(kind), static_cast<uint64_t>(entry.kind), token},
               "An animation token is of another kind", KHAOZ_ERROR_WRONG_KIND);
    previous = std::exchange(entry.object, std::move(object));
}

void registry::release(khaoz_animation_token token) {
    std::shared_ptr<void> released;
    {
        const std::lock_guard lock(mutex_);
        slot& entry = resolve(token, {});
        released = std::move(entry.object);
        // A slot whose generation would wrap is never used again.
        if (entry.generation != std::numeric_limits<uint32_t>::max()) {
            ++entry.generation;
            free_.push_back(static_cast<uint32_t>((token & index_mask) - 1U));
        }
    }
}

std::shared_ptr<void> registry::find(khaoz_animation_token token, token_kind kind, where at) {
    const std::lock_guard lock(mutex_);
    slot& entry = resolve(token, at);
    if (entry.kind != kind)
        refuse(KHAOZ_ANIMATION_REASON_WRONG_KIND, at,
               {static_cast<uint64_t>(kind), static_cast<uint64_t>(entry.kind), token},
               "An animation token is of another kind", KHAOZ_ERROR_WRONG_KIND);
    return entry.object;
}

} // namespace khaoz::render::animation
