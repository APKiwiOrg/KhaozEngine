#pragma once

#include "khaoz/khaoz_tiles.h"

#include <bit>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <span>

namespace khaoz::worlddata::tiles {

template <class T> [[nodiscard]] bool valid_span(const T* data, std::size_t count) noexcept {
    if (count == 0)
        return true;
    const auto start = std::bit_cast<std::uintptr_t>(data);
    return data != nullptr && start % alignof(T) == 0 &&
           count <= (std::numeric_limits<std::uintptr_t>::max() - start) / sizeof(T);
}

[[nodiscard]] bool overlaps(std::span<const uint8_t> first, const uint32_t* second) noexcept;
[[nodiscard]] khaoz_status byte_view(const khaoz_tiles_byte_view* input, std::span<const uint8_t>& bytes) noexcept;
[[nodiscard]] bool valid_payload(uint8_t type, bool present, std::span<const uint8_t> bytes) noexcept;

} // namespace khaoz::worlddata::tiles
