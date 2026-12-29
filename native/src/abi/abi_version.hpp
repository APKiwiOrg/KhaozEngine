#pragma once

#include <cstdint>

namespace khaoz {

// Library code asks for the number here, so that only this function's source is compiled again when it changes.
[[nodiscard]] std::uint32_t current_abi_version() noexcept;

} // namespace khaoz
