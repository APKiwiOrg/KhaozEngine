#include "khaoz/khaoz_core.h"

#include <stddef.h>

typedef struct fixture_record {
    uint32_t kind;
    uint32_t flags;
    uint64_t handle;
} fixture_record;

typedef struct mismatched_fixture_record {
    uint32_t flags;
    uint32_t kind;
    uint64_t handle;
} mismatched_fixture_record;

#define LAYOUT_VALUES(record)                                                                                          \
    {sizeof(record), offsetof(record, kind), offsetof(record, flags), offsetof(record, handle)}

KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_abi_layout(uint32_t mismatch, uint32_t member) {
    static const uint32_t layouts[][4] = {LAYOUT_VALUES(fixture_record), LAYOUT_VALUES(mismatched_fixture_record)};
    return layouts[mismatch][member];
}
