#include "khaoz/khaoz_checkpoint.h"

#include <stddef.h>

KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_checkpoint_layout(uint32_t record, uint32_t member) {
    static const uint32_t layout[] = {
        3,
        sizeof(khaoz_trace_scalar_header),
        offsetof(khaoz_trace_scalar_header, value_bits),
        offsetof(khaoz_trace_scalar_header, name_bytes),
        offsetof(khaoz_trace_scalar_header, reserved),
    };
    return record == 0 && member < sizeof(layout) / sizeof(layout[0]) ? layout[member] : UINT32_MAX;
}
