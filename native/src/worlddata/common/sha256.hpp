#pragma once

#include <array>
#include <cstddef>
#include <cstdint>
#include <span>

namespace khaoz::worlddata {

using digest256 = std::array<std::byte, 32>;

[[nodiscard]] digest256 sha256(std::span<const std::byte> input);

namespace detail {

enum class sha256_backend : std::uint8_t { portable, arm_sha2, x86_sha };

[[nodiscard]] sha256_backend selected_sha256_backend() noexcept;
void check_sha256_length(std::uint64_t length);

} // namespace detail

} // namespace khaoz::worlddata
