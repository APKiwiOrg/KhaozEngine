#pragma once

#include "refusal.hpp"

#include <algorithm>
#include <cstdint>
#include <string_view>

namespace khaoz::worlddata::map {

/// The order of C#'s StringComparer.Ordinal, which compares UTF-16 units.
[[nodiscard]] inline int ordinal_compare(std::string_view first, std::string_view second) noexcept {
    const auto [a, b] = std::mismatch(first.begin(), first.end(), second.begin(), second.end());
    if (a == first.end() || b == second.end())
        return first.size() < second.size() ? -1 : first.size() > second.size() ? 1 : 0;
    const auto x = static_cast<unsigned char>(*a);
    const auto y = static_cast<unsigned char>(*b);
    // UTF-16 puts a surrogate pair before the last two UTF-8 ranges in the BMP.
    const auto rank = [](unsigned char ch) { return ch >= 0xf0U ? ch - 2 : ch >= 0xeeU ? ch + 8 : ch; };
    return rank(x) < rank(y) ? -1 : 1;
}

struct ordinal_less {
    using is_transparent = void;
    [[nodiscard]] bool operator()(std::string_view a, std::string_view b) const noexcept {
        return ordinal_compare(a, b) < 0;
    }
};

/// A substr that cannot throw: both ends stop at the end of the text.
[[nodiscard]] inline std::string_view clamped_substr(std::string_view text, std::size_t start,
                                                     std::size_t size) noexcept {
    const auto from = std::min(start, text.size());
    return {text.data() + from, std::min(size, text.size() - from)};
}

/// The order of C#'s patch keys: surface, then slot Z, then slot X.
[[nodiscard]] inline int key_compare(patch_key_view a, patch_key_view b) noexcept {
    if (const auto order = ordinal_compare(a.surface_id, b.surface_id); order != 0)
        return order;
    if (a.slot_z != b.slot_z)
        return a.slot_z < b.slot_z ? -1 : 1;
    return a.slot_x < b.slot_x ? -1 : a.slot_x > b.slot_x ? 1 : 0;
}

[[nodiscard]] inline std::size_t utf16_length(std::string_view text) noexcept {
    std::size_t units = 0;
    for (const auto character : text) {
        const auto byte = static_cast<unsigned char>(character);
        units += byte < 0x80U || byte >= 0xc0U;
        units += byte >= 0xf0U;
    }
    return units;
}

/// C#'s string.IsNullOrWhiteSpace.
[[nodiscard]] inline bool blank(std::string_view text) noexcept {
    while (!text.empty()) {
        const auto lead = static_cast<unsigned char>(text.front());
        const std::size_t width = lead < 0x80 ? 1 : lead < 0xe0 ? 2 : lead < 0xf0 ? 3 : 4;
        if (width > text.size())
            return false;
        auto value = static_cast<std::uint32_t>(lead & (0x7fU >> (width == 1 ? 0 : width)));
        for (std::size_t i = 1; i < width; ++i)
            value = (value << 6U) | (static_cast<unsigned char>(text[i]) & 0x3fU);
        if (!(value == 0x20 || (value >= 9 && value <= 13) || value == 0x85 || value == 0xa0 || value == 0x1680 ||
              (value >= 0x2000 && value <= 0x200a) || value == 0x2028 || value == 0x2029 || value == 0x202f ||
              value == 0x205f || value == 0x3000))
            return false;
        text.remove_prefix(width);
    }
    return true;
}

} // namespace khaoz::worlddata::map
