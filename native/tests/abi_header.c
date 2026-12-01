#include "khaoz/khaoz_native.h"

_Static_assert(sizeof(khaoz_status) == sizeof(int32_t), "status width");
_Static_assert(_Generic((khaoz_status)0, int32_t: 1, default: 0), "status type");
_Static_assert(_Generic(&khaoz_native_abi_version, uint32_t(KHAOZ_CALL*)(void): 1, default: 0), "version signature");
_Static_assert(_Generic(&khaoz_last_error_message, uint32_t(KHAOZ_CALL*)(char*, uint32_t): 1, default: 0),
               "error signature");

int main(void) {
    char message = '?';
    return khaoz_native_abi_version() != KHAOZ_NATIVE_ABI_VERSION || khaoz_last_error_message(&message, 1u) != 0u ||
           message != '\0';
}
