#pragma once

#include <array>
#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <map>
#include <vector>

namespace khaoz::render {

using outline_position = std::array<std::uint32_t, 3>;

inline std::uint32_t outline_position_lane(float value) noexcept {
    constexpr std::uint32_t magnitude_mask = 0x7fffffff;
    constexpr std::uint32_t infinity = 0x7f800000;
    const auto bits = std::bit_cast<std::uint32_t>(value);
    const auto magnitude = bits & magnitude_mask;
    // Vector3.Equals treats both zero signs and every NaN payload as equal.
    return magnitude == 0 ? 0 : magnitude > infinity ? infinity + 1 : bits;
}

class outline_position_table {
  public:
    explicit outline_position_table(std::size_t vertices) : slots_(std::bit_ceil(vertices * 2), empty) {}

    template <class Groups>
    std::uint32_t resolve(const outline_position& key, std::uint32_t next, const Groups& groups) {
        const auto mask = slots_.size() - 1;
        auto bucket = hash(key) & mask;
        // An ordered overflow bounds the work even when every position hashes to the same bucket.
        for (int probe = 0; probe < 16; ++probe) {
            auto& index = slots_[bucket];
            if (index == empty) {
                index = next;
                return next;
            }
            if (groups[index].key == key)
                return index;
            bucket = (bucket + 1) & mask;
        }
        return overflow_.try_emplace(key, next).first->second;
    }

  private:
    static constexpr auto empty = std::numeric_limits<std::uint32_t>::max();

    static std::size_t hash(const outline_position& key) noexcept {
        auto value = static_cast<std::uint64_t>(key[0]) * UINT64_C(0x9e3779b185ebca87);
        value ^= static_cast<std::uint64_t>(key[1]) * UINT64_C(0xc2b2ae3d27d4eb4f);
        value ^= static_cast<std::uint64_t>(key[2]) * UINT64_C(0x165667b19e3779f9);
        value = (value ^ (value >> 33U)) * UINT64_C(0xff51afd7ed558ccd);
        return static_cast<std::size_t>(value ^ (value >> 33U));
    }

    std::vector<std::uint32_t> slots_;
    std::map<outline_position, std::uint32_t> overflow_;
};

} // namespace khaoz::render
