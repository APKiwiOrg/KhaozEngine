#include "khaoz/khaoz_native.h"

#include <stddef.h>

_Static_assert(sizeof(khaoz_status) == sizeof(int32_t), "status width");
_Static_assert(_Generic((khaoz_status)0, int32_t: 1, default: 0), "status type");
_Static_assert(_Generic(&khaoz_native_abi_version, uint32_t(KHAOZ_CALL*)(void): 1, default: 0), "version signature");
_Static_assert(_Generic(&khaoz_last_error_message, uint32_t(KHAOZ_CALL*)(char*, uint32_t): 1, default: 0),
               "error signature");

_Static_assert(sizeof(khaoz_trace_scalar_header) == 16, "trace scalar header width");
_Static_assert(offsetof(khaoz_trace_scalar_header, value_bits) == 0, "trace value offset");
_Static_assert(offsetof(khaoz_trace_scalar_header, name_bytes) == 8, "trace name length offset");
_Static_assert(offsetof(khaoz_trace_scalar_header, reserved) == 12, "trace reserved offset");

int main(void) {
    char message = '?';
    return khaoz_native_abi_version() != 4u || khaoz_last_error_message(&message, 1u) != 0u || message != '\0';
}
