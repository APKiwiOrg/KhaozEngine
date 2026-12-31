#pragma once

#include "map.hpp"

#include <bit>

namespace khaoz::worlddata::nav {

inline constexpr uint8_t every_exit = 0xff;
inline constexpr unsigned orthogonals = 4;
inline constexpr unsigned orthogonal_exits = (1u << orthogonals) - 1;

/// The orthogonal neighbours beside each set of diagonals.
inline constexpr auto companions = [] {
    std::array<uint8_t, std::size_t{1} << orthogonals> result{};
    for (unsigned diagonals = 0; diagonals < result.size(); ++diagonals)
        for (unsigned i = 0; i < orthogonals; ++i)
            if ((diagonals >> i & 1u) != 0) {
                const auto [x, z] = directions[orthogonals + i];
                result[diagonals] |= static_cast<uint8_t>(1u << (x > 0 ? 0u : 1u) | 1u << (z > 0 ? 2u : 3u));
            }
    return result;
}();

/// The exits that the open orthogonal neighbours leave: a diagonal needs both of its companions.
inline constexpr auto corners = [] {
    std::array<uint8_t, std::size_t{1} << orthogonals> result{};
    for (unsigned open = 0; open < result.size(); ++open) {
        unsigned exits = orthogonal_exits;
        for (unsigned i = 0; i < orthogonals; ++i)
            if (const unsigned beside = companions[std::size_t{1} << i]; (open & beside) == beside)
                exits |= 1u << (orthogonals + i);
        result[open] = static_cast<uint8_t>(exits);
    }
    return result;
}();

/// Of some exits of a cell, the ones that a question may take. Open says whether the neighbour in a direction may be
/// entered, and an exit is certain when it cannot lead to a closed one.
template <class Open> [[nodiscard]] uint8_t open_exits(unsigned exits, bool certain, Open open) noexcept {
    const unsigned straight = exits & orthogonal_exits;
    unsigned around = certain ? straight : 0;
    for (unsigned ask = (companions[exits >> orthogonals] | straight) & ~around; ask != 0; ask &= ask - 1) {
        const auto i = static_cast<unsigned>(std::countr_zero(ask));
        around |= static_cast<unsigned>(open(i)) << i;
    }
    exits &= corners[around];
    if (certain)
        return static_cast<uint8_t>(exits);
    exits &= around | ~orthogonal_exits;
    for (unsigned ask = exits & ~orthogonal_exits; ask != 0; ask &= ask - 1)
        if (const auto i = static_cast<unsigned>(std::countr_zero(ask)); !open(i))
            exits &= ~(1u << i);
    return static_cast<uint8_t>(exits);
}

} // namespace khaoz::worlddata::nav
