#include "khaoz/khaoz_abi_version.h"
#include "khaoz/khaoz_core.h"

#include <stdlib.h>

KHAOZ_API uint32_t KHAOZ_CALL khaoz_native_abi_version(void) { return KHAOZ_NATIVE_ABI_VERSION; }

KHAOZ_API uint32_t KHAOZ_CALL khaoz_last_error_message(char* dst, uint32_t cap) {
    if (dst && cap)
        dst[0] = '\0';
    return 0;
}

KHAOZ_API void KHAOZ_CALL khaoz_physics_world_create(void) { abort(); }
KHAOZ_API void KHAOZ_CALL khaoz_physics_world_destroy(void) { abort(); }
KHAOZ_API void KHAOZ_CALL khaoz_physics_apply(void) { abort(); }
KHAOZ_API void KHAOZ_CALL khaoz_physics_step_prepare(void) { abort(); }
KHAOZ_API void KHAOZ_CALL khaoz_physics_publish(void) { abort(); }

KHAOZ_API void KHAOZ_CALL khaoz_physics_install_shape(void) { abort(); }
KHAOZ_API void KHAOZ_CALL khaoz_physics_shape_geometry(void) { abort(); }
KHAOZ_API void KHAOZ_CALL khaoz_physics_query(void) { abort(); }
