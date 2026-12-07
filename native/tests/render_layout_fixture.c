#include "khaoz/khaoz_render.h"

#include <stddef.h>

#define OFFSET(record, field) offsetof(khaoz_render_##record, field)
#define SIZE(record) sizeof(khaoz_render_##record)

KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_render_abi_layout(uint32_t member) {
    static const uint32_t layout[] = {
        SIZE(renderer_desc),
        OFFSET(renderer_desc, size),
        OFFSET(renderer_desc, version),
        OFFSET(renderer_desc, device),
        SIZE(refusal),
        OFFSET(refusal, reason),
        OFFSET(refusal, descriptor_value),
        OFFSET(refusal, device),
        OFFSET(refusal, renderer),
    };
    return member < sizeof(layout) / sizeof(layout[0]) ? layout[member] : UINT32_MAX;
}
