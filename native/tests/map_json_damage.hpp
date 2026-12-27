#pragma once

#include <cstddef>
#include <cstdint>
#include <span>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

/// Seeded JSON documents and damages, made the same way by the C# traces.
namespace map_trace {

[[nodiscard]] std::uint32_t next(std::uint32_t seed) noexcept;

struct dice {
    std::uint32_t state;

    [[nodiscard]] std::uint32_t roll() noexcept { return state = next(state); }
    [[nodiscard]] std::size_t below(std::size_t count) noexcept { return roll() % count; }
};

struct member;

struct tree {
    char shape = 'v';
    std::string token;
    std::vector<member> items;
};

struct member {
    std::string name;
    tree value;
};

[[nodiscard]] tree raw(std::string_view token);
[[nodiscard]] tree text(std::string_view content);
[[nodiscard]] tree number(std::int64_t value);
[[nodiscard]] tree object(std::vector<std::pair<std::string_view, tree>> members);
[[nodiscard]] tree array(std::vector<tree> items);
[[nodiscard]] std::string serialize(const tree& value);

[[nodiscard]] inline std::string_view pick(dice& roll, std::span<const std::string_view> pool) noexcept {
    return pool[roll.below(pool.size())];
}

template <typename T> void shuffle(dice& roll, std::vector<T>& values) {
    for (std::size_t i = values.size(); i > 1; --i)
        std::swap(values[i - 1], values[roll.below(i)]);
}

/// Damages one member or element. Every other time it looks inside the member of the focus name.
void damage_member(tree& root, dice& roll, std::string_view focus);

enum class byte_damage : std::uint8_t { flip, remove, move, repeat, cut };
void damage_bytes(std::string& bytes, dice& roll, byte_damage kind);

} // namespace map_trace
