#include "khaoz/khaoz_core.h"

#include <stddef.h>

uint32_t KHAOZ_CALL khaoz_last_error_message(char* dst, uint32_t cap) {
    if (dst != NULL && cap != 0)
        dst[0] = '\0';
    return 0;
}
