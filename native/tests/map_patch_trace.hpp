#pragma once

#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace map_patch_tests {

struct input_case {
    std::string name;
    std::string wire;
};

inline constexpr std::uint32_t group_seed = 0x352eb791;

[[nodiscard]] std::uint32_t next(std::uint32_t seed) noexcept;
[[nodiscard]] std::string valid(int width, int depth, std::uint32_t seed, std::string_view record);
[[nodiscard]] std::string damaged(unsigned rule, std::uint32_t seed);
[[nodiscard]] std::vector<input_case> directed();
[[nodiscard]] std::string evaluate(std::string_view bytes, bool require_round_trip);
[[nodiscard]] std::string hash(std::string_view bytes);

} // namespace map_patch_tests
