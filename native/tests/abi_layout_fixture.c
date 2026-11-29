#include "khaoz/khaoz_gpu.h"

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

KHAOZ_API uint32_t KHAOZ_CALL khaoz_test_gpu_abi_layout(uint32_t member) {
    static const uint32_t layout[] = {
        sizeof(khaoz_gpu_device_desc),
        offsetof(khaoz_gpu_device_desc, size),
        offsetof(khaoz_gpu_device_desc, version),
        offsetof(khaoz_gpu_device_desc, validation),
        offsetof(khaoz_gpu_device_desc, adapter_name),
        offsetof(khaoz_gpu_device_desc, select_adapter),
        offsetof(khaoz_gpu_device_desc, selection_context),
        offsetof(khaoz_gpu_device_desc, validation_sink),
        offsetof(khaoz_gpu_device_desc, validation_context),
        sizeof(khaoz_gpu_adapter),
        offsetof(khaoz_gpu_adapter, name),
        offsetof(khaoz_gpu_adapter, rejection),
        offsetof(khaoz_gpu_adapter, persistent_id),
        offsetof(khaoz_gpu_adapter, adapter_class),
        offsetof(khaoz_gpu_adapter, software_adapter),
        sizeof(khaoz_gpu_buffer_desc),
        offsetof(khaoz_gpu_buffer_desc, size),
        offsetof(khaoz_gpu_buffer_desc, version),
        offsetof(khaoz_gpu_buffer_desc, size_bytes),
        offsetof(khaoz_gpu_buffer_desc, usage),
        sizeof(khaoz_gpu_refusal),
        offsetof(khaoz_gpu_refusal, reason),
        offsetof(khaoz_gpu_refusal, driver_result),
        offsetof(khaoz_gpu_refusal, subject),
        offsetof(khaoz_gpu_refusal, expected_owner),
        offsetof(khaoz_gpu_refusal, actual_owner),
        offsetof(khaoz_gpu_refusal, expected_kind),
        offsetof(khaoz_gpu_refusal, actual_kind),
        sizeof(khaoz_gpu_device_info),
        offsetof(khaoz_gpu_device_info, adapter_name),
        offsetof(khaoz_gpu_device_info, validation_armed),
        offsetof(khaoz_gpu_device_info, validation_errors),
        offsetof(khaoz_gpu_device_info, software_adapter),
        offsetof(khaoz_gpu_device_info, device_lost),
    };
    return member < sizeof(layout) / sizeof(layout[0]) ? layout[member] : 0;
}
