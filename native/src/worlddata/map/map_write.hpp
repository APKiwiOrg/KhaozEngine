#pragma once

#include <algorithm>
#include <charconv>
#include <cstddef>
#include <cstdint>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

template <typename Emit> void with_signed_decimal(std::int64_t value, Emit emit) {
    char text[20];
    const auto end = std::to_chars(text, text + sizeof(text), value).ptr;
    emit(std::string_view(text, static_cast<std::size_t>(end - text)));
}

/// Equal keys keep their input positions without a second sorting buffer.
template <typename T, typename Compare> auto stable_row_order(std::span<const T> rows, Compare compare) {
    std::vector<const T*> order;
    order.reserve(rows.size());
    for (const auto& row : rows)
        order.push_back(&row);
    std::ranges::sort(order, [&](const T* left, const T* right) {
        const auto by_key = compare(*left, *right);
        return by_key == 0 ? left < right : by_key < 0;
    });
    return order;
}

} // namespace khaoz::worlddata::map
