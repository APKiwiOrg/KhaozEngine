#pragma once

#include <stdint.h>

namespace khaoz::gpu {

// The C enum's underlying type can differ between compilers even though ABI fields have fixed widths.
template <class Enum> constexpr uint32_t abi_u32(Enum value) noexcept { return static_cast<uint32_t>(value); }

} // namespace khaoz::gpu
