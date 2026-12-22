#pragma once

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::worlddata {

using digest256 = std::array<std::byte, 32>;

[[nodiscard]] digest256 sha256(std::span<const std::byte> input);

namespace detail {

void check_sha256_length(std::uint64_t length);

}

} // namespace khaoz::worlddata
