#include "khaoz/khaoz_abi_version.h"
#include "khaoz/khaoz_core.h"

uint32_t KHAOZ_CALL khaoz_native_abi_version(void) { return KHAOZ_NATIVE_ABI_VERSION - 1u; }

uint32_t KHAOZ_CALL khaoz_last_error_message(char* dst, uint32_t cap) {
    if (dst != nullptr && cap > 0) {
        dst[0] = '\0';
    }
    return 0u;
}
