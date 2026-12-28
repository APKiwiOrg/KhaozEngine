#pragma once

#include "map_json_damage.hpp"

#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace map_patch_tests {

struct input_case {
    std::string name;
    std::string wire;
};

struct dimensions {
    unsigned width;
    unsigned depth;
};

inline constexpr std::uint32_t group_seed = 0x352eb791;

using map_trace::next;

[[nodiscard]] std::string valid(dimensions size, std::uint32_t seed, std::string_view record);
/// A valid patch with varied records and lists.
[[nodiscard]] std::string rich(std::uint32_t seed);
/// A rich patch with one to three of its members or elements damaged.
[[nodiscard]] std::string damaged_members(std::uint32_t seed);
/// A rich patch with one to three damages of its bytes.
[[nodiscard]] std::string damaged_bytes(map_trace::byte_damage kind, std::uint32_t seed);
[[nodiscard]] std::vector<input_case> directed();
[[nodiscard]] std::string evaluate(std::string_view bytes, bool require_round_trip);
[[nodiscard]] std::string hash(std::string_view bytes);

} // namespace map_patch_tests
