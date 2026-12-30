#include "khaoz/khaoz_abi_version.h"
#include "khaoz/khaoz_gpu.h"

#include <stdlib.h>

uint32_t KHAOZ_CALL khaoz_native_abi_version(void) { return KHAOZ_NATIVE_ABI_VERSION; }

uint32_t KHAOZ_CALL khaoz_last_error_message(char* dst, uint32_t cap) {
    if (dst != 0 && cap != 0)
        dst[0] = 0;
    return 0;
}

khaoz_status KHAOZ_CALL khaoz_gpu_device_create(const khaoz_gpu_device_desc* desc, khaoz_gpu_handle* device,
                                                khaoz_gpu_refusal* refusal) {
    (void)desc;
    (void)device;
    (void)refusal;
    abort();
}
