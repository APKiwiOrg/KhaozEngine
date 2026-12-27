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

struct dimensions {
    unsigned width;
    unsigned depth;
};

enum class mutation_rule : std::uint8_t {
    flip,
    cut,
    remove,
    repeat,
    move,
    rename,
    dimension,
    surface_text,
    trailing,
    base64,
};

inline constexpr std::uint32_t group_seed = 0x352eb791;

[[nodiscard]] std::uint32_t next(std::uint32_t seed) noexcept;
[[nodiscard]] std::string valid(dimensions size, std::uint32_t seed, std::string_view record);
[[nodiscard]] std::string damaged(mutation_rule rule, std::uint32_t seed);
[[nodiscard]] std::vector<input_case> directed();
[[nodiscard]] std::string evaluate(std::string_view bytes, bool require_round_trip);
[[nodiscard]] std::string hash(std::string_view bytes);

} // namespace map_patch_tests
