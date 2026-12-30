#pragma once

#include "map_text.hpp"
#include "refusal.hpp"

#include <algorithm>
#include <array>
#include <cstddef>
#include <string_view>

namespace khaoz::worlddata::map {

struct prefab_child_name {
    std::array<std::string_view, 5> pieces{};

    [[nodiscard]] int compare(const prefab_child_name& other) const noexcept {
        auto a = pieces.begin();
        auto b = other.pieces.begin();
        std::string_view left;
        std::string_view right;
        for (;;) {
            while (left.empty() && a != pieces.end())
                left = *a++;
            while (right.empty() && b != other.pieces.end())
                right = *b++;
            if (left.empty() || right.empty())
                return left.empty() ? (right.empty() ? 0 : -1) : 1;
            const auto count = std::min(left.size(), right.size());
            if (const auto order = clamped_substr(left, 0, count).compare(clamped_substr(right, 0, count)); order != 0)
                return order;
            left.remove_prefix(count);
            right.remove_prefix(count);
        }
    }

    [[nodiscard]] refusal_text diagnostic() const noexcept {
        std::array<char, refusal_text::capacity + 1> text{};
        std::size_t used = 0;
        for (const auto piece : pieces) {
            const auto count = std::min(text.size() - used, piece.size());
            if (count == 0)
                continue;
            std::copy_n(piece.begin(), count, text.begin() + static_cast<std::ptrdiff_t>(used));
            used += count;
        }
        return std::string_view(text.data(), used);
    }
};

} // namespace khaoz::worlddata::map
