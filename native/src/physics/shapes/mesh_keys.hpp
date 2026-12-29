#pragma once

#include "khaoz/khaoz_shapes.h"

#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <map>
#include <utility>
#include <vector>

namespace khaoz::physics {

using PositionKey = std::array<uint32_t, 3>;

inline PositionKey position_key(khaoz_vec3 point) {
    const auto bits = [](float value) { return value == 0 ? 0u : std::bit_cast<uint32_t>(value); };
    return {bits(point.x), bits(point.y), bits(point.z)};
}

// Numbers keys in the order of their first use. The probe limit keeps chosen collisions from costing quadratic time.
template <class Key> class FirstUseIds {
  public:
    explicit FirstUseIds(size_t expected) : slots_(std::bit_ceil(2 * expected)) {}

    std::pair<uint32_t, bool> add(const Key& key) {
        const size_t start = hash(key), mask = slots_.size() - 1;
        for (size_t probe = 0; probe < probe_limit; ++probe) {
            auto& slot = slots_[(start + probe) & mask];
            if (slot.id == unused) {
                slot = {key, count_++};
                return {slot.id, true};
            }
            if (slot.key == key)
                return {slot.id, false};
        }
        const auto [entry, added] = overflow_.try_emplace(key, count_);
        count_ += added ? 1 : 0;
        return {entry->second, added};
    }

    uint32_t count() const { return count_; }

  private:
    static constexpr size_t probe_limit = 16;
    static constexpr uint32_t unused = std::numeric_limits<uint32_t>::max();

    struct Slot {
        Key key{};
        uint32_t id = unused;
    };

    static size_t hash(const Key& key) {
        uint64_t mixed = 0;
        for (const auto word : std::bit_cast<std::array<uint32_t, sizeof(Key) / sizeof(uint32_t)>>(key)) {
            mixed = (mixed ^ word) * 0x9E3779B97F4A7C15u;
            mixed ^= mixed >> 32u;
        }
        return size_t(mixed);
    }

    std::vector<Slot> slots_;
    std::map<Key, uint32_t> overflow_;
    uint32_t count_ = 0;
};

} // namespace khaoz::physics
