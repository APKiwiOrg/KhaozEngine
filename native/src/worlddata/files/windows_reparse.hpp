#pragma once

#include <cstdint>

namespace khaoz::worlddata::files {

constexpr bool windows_name_surrogate(std::uint32_t tag) noexcept { return (tag & 0x20000000U) != 0; }

} // namespace khaoz::worlddata::files
