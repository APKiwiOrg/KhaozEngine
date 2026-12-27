#pragma once

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <optional>
#include <span>

namespace khaoz::render {

// A buffer, the size reply of a copy and the room its caller offers all count bytes in 32 bits.
constexpr uint64_t most_items(uint32_t item_bytes) noexcept {
    return std::numeric_limits<uint32_t>::max() / item_bytes;
}

// How many more items one buffer takes behind those already in it.
constexpr uint64_t items_left(uint32_t item_bytes, uint64_t taken) noexcept {
    return most_items(item_bytes) - std::min(taken, most_items(item_bytes));
}

constexpr std::optional<uint32_t> reported_size(uint64_t bytes) noexcept {
    return bytes > std::numeric_limits<uint32_t>::max() ? std::nullopt : std::optional{static_cast<uint32_t>(bytes)};
}

// A byte counter of a result stops at the largest number it names.
constexpr void add_bytes(uint32_t& counter, uint64_t bytes) noexcept {
    counter += static_cast<uint32_t>(std::min(bytes, uint64_t{std::numeric_limits<uint32_t>::max() - counter}));
}

// Copies bytes the caller has room for. No destination and no room only asks for the size. A size no 32 bits name is
// reported as zero and refused.
inline bool copy_payload(std::span<const std::byte> bytes, void* destination, uint32_t capacity,
                         uint32_t& size) noexcept {
    const auto reported = reported_size(bytes.size());
    size = reported.value_or(0);
    if (!reported)
        return false;
    if (destination == nullptr)
        return capacity == 0;
    if (capacity < *reported)
        return false;
    if (!bytes.empty())
        std::memcpy(destination, bytes.data(), bytes.size());
    return true;
}

} // namespace khaoz::render
