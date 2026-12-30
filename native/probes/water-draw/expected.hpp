#pragma once

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string_view>

namespace water {

// In the order in which the shader makes them.
enum traced_value : uint8_t {
    world_x,
    world_z,
    origin_x,
    local_x,
    local_z,
    ordinal,
    numerator,
    determinant,
    quotient,
    product_19,
    signed_depth,
    fade,
    value_count
};

inline constexpr uint32_t first_step = 16;
inline constexpr uint32_t step_count = 23;
inline constexpr uint32_t not_reached = 0xffffffff;

// The position as the shader reports it, as bits.
struct found_position {
    uint32_t x;
    uint32_t z;
};

struct expected_values {
    std::array<uint32_t, value_count> values;
    std::array<uint32_t, step_count> steps;
};

std::string_view name_of(uint32_t which);

// The shader's own arithmetic in plain binary32, from the position that the pixel got.
expected_values expect(std::span<const std::byte> constants, std::span<const float> field, found_position found);

// Where the ray of a pixel meets the still water, for the position itself.
std::array<float, 2> still_water(std::span<const std::byte> constants, std::size_t pixel);

// All values are exact except the position and the fade, which the driver may round in its own way.
struct comparison {
    uint32_t which;
    uint32_t found;
    uint32_t wanted;

    [[nodiscard]] bool same() const;
};

} // namespace water
