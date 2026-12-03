#include "khaoz/khaoz_checkpoint.h"

#include <stddef.h>

KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_checkpoint_layout(uint32_t record, uint32_t member) {
    static const uint32_t trace[] = {
        3,
        sizeof(khaoz_trace_scalar_header),
        offsetof(khaoz_trace_scalar_header, value_bits),
        offsetof(khaoz_trace_scalar_header, name_bytes),
        offsetof(khaoz_trace_scalar_header, reserved),
    };
    static const uint32_t binding[] = {
        4,
        sizeof(khaoz_checkpoint_body_binding),
        offsetof(khaoz_checkpoint_body_binding, body),
        offsetof(khaoz_checkpoint_body_binding, shape),
        offsetof(khaoz_checkpoint_body_binding, logical_id),
        offsetof(khaoz_checkpoint_body_binding, mobility),
    };
    if (record == 0 && member < sizeof(trace) / sizeof(trace[0]))
        return trace[member];
    if (record == 1 && member < sizeof(binding) / sizeof(binding[0]))
        return binding[member];
    return UINT32_MAX;
}
