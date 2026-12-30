#include "abi_version.hpp"

#include "khaoz/khaoz_abi_version.h"
#include "khaoz/khaoz_core.h"

uint32_t KHAOZ_CALL khaoz_native_abi_version(void) { return KHAOZ_NATIVE_ABI_VERSION; }

std::uint32_t khaoz::current_abi_version() noexcept { return KHAOZ_NATIVE_ABI_VERSION; }
