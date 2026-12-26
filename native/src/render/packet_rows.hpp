#pragma once

#include <cstddef>
#include <cstring>
#include <span>

namespace khaoz::render {

template <typename Row> std::size_t packet_row_count(std::span<const std::byte> rows) noexcept {
    return rows.size() / sizeof(Row);
}

template <typename Row> Row packet_row(std::span<const std::byte> rows, std::size_t index) noexcept {
    Row row{};
    std::memcpy(&row, rows.subspan(index * sizeof(Row), sizeof(Row)).data(), sizeof(Row));
    return row;
}

} // namespace khaoz::render
