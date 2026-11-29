#ifndef KHAOZ_GPU_H
#define KHAOZ_GPU_H

#include "khaoz_core.h"

#ifdef __cplusplus
extern "C" {
#endif

#define KHAOZ_GPU_DESCRIPTOR_VERSION 2u

typedef uint64_t khaoz_gpu_handle;

enum khaoz_gpu_reason {
    KHAOZ_GPU_REASON_NONE = 0,
    KHAOZ_GPU_REASON_DESCRIPTOR = 1,
    KHAOZ_GPU_REASON_STALE = 2,
    KHAOZ_GPU_REASON_KIND = 3,
    KHAOZ_GPU_REASON_OWNER = 4,
    KHAOZ_GPU_REASON_LOADER = 5,
    KHAOZ_GPU_REASON_NO_DRIVER = 6,
    KHAOZ_GPU_REASON_ADAPTER = 7,
    KHAOZ_GPU_REASON_UNSUPPORTED = 8,
    KHAOZ_GPU_REASON_RECORDING = 9,
    KHAOZ_GPU_REASON_NOT_RECORDING = 10,
    KHAOZ_GPU_REASON_NOT_SEALED = 11,
    KHAOZ_GPU_REASON_ALREADY_SEALED = 12,
    KHAOZ_GPU_REASON_FENCE_BUSY = 13,
    KHAOZ_GPU_REASON_RANGE = 14,
    KHAOZ_GPU_REASON_ALIGNMENT = 15,
    KHAOZ_GPU_REASON_OVERLAP = 16,
    KHAOZ_GPU_REASON_STAGING = 17,
    KHAOZ_GPU_REASON_MAPPED = 18,
    KHAOZ_GPU_REASON_NOT_MAPPED = 19,
    KHAOZ_GPU_REASON_DEVICE_LOST = 20,
    KHAOZ_GPU_REASON_DRIVER = 21,
    KHAOZ_GPU_REASON_VALIDATION = 22,
    KHAOZ_GPU_REASON_INVALID_ARGUMENT = 23,
    KHAOZ_GPU_REASON_NO_DEVICES = 24,
    KHAOZ_GPU_REASON_LOADER_ENTRY_POINT = 25,
    KHAOZ_GPU_REASON_LOADER_VERSION = 26
};

enum khaoz_gpu_kind {
    KHAOZ_GPU_KIND_DEVICE = 1,
    KHAOZ_GPU_KIND_BUFFER = 2,
    KHAOZ_GPU_KIND_COMMANDS = 3,
    KHAOZ_GPU_KIND_FENCE = 4
};

enum khaoz_gpu_buffer_usage {
    KHAOZ_GPU_BUFFER_VERTEX = 1,
    KHAOZ_GPU_BUFFER_INDEX = 2,
    KHAOZ_GPU_BUFFER_UNIFORM = 4,
    KHAOZ_GPU_BUFFER_STRUCTURED_READ = 8,
    KHAOZ_GPU_BUFFER_STRUCTURED_WRITE = 16,
    KHAOZ_GPU_BUFFER_INDIRECT = 32,
    KHAOZ_GPU_BUFFER_DYNAMIC = 64,
    KHAOZ_GPU_BUFFER_STAGING = 128
};

enum khaoz_gpu_map_mode { KHAOZ_GPU_MAP_READ = 0, KHAOZ_GPU_MAP_WRITE = 1, KHAOZ_GPU_MAP_READ_WRITE = 2 };

typedef struct khaoz_gpu_refusal {
    uint32_t reason;
    int32_t driver_result;
    khaoz_gpu_handle subject;
    khaoz_gpu_handle expected_owner;
    khaoz_gpu_handle actual_owner;
    uint32_t expected_kind;
    uint32_t actual_kind;
} khaoz_gpu_refusal;

enum khaoz_gpu_validation_mode {
    KHAOZ_GPU_VALIDATION_OFF = 0,
    KHAOZ_GPU_VALIDATION_ON = 1,
    KHAOZ_GPU_VALIDATION_STRICT = 2,
    KHAOZ_GPU_VALIDATION_SYNC = 3
};

enum khaoz_gpu_adapter_class {
    KHAOZ_GPU_ADAPTER_OTHER = 0,
    KHAOZ_GPU_ADAPTER_INTEGRATED = 1,
    KHAOZ_GPU_ADAPTER_DISCRETE = 2,
    KHAOZ_GPU_ADAPTER_VIRTUAL = 3,
    KHAOZ_GPU_ADAPTER_CPU = 4
};

typedef struct khaoz_gpu_adapter {
    const char* name;
    const char* rejection;
    uint8_t persistent_id[16];
    uint32_t adapter_class;
    uint32_t software_adapter;
} khaoz_gpu_adapter;

/* The adapter array and its strings are borrowed only during selection. Return -1 to decline all candidates. */
/* The selector may create another device. */
typedef int32_t(KHAOZ_CALL* khaoz_gpu_select_adapter)(const khaoz_gpu_adapter* adapters, uint32_t count, void* context);

/* The sink and context remain valid through device destruction. */
/* Messages are delivered at blocking API boundaries. */
/* The sink borrows the text during delivery and must avoid reentering GPU calls. */
typedef void(KHAOZ_CALL* khaoz_gpu_validation_sink)(void* context, uint32_t is_error, int32_t message_id,
                                                    const char* message_name, const char* diagnostic);

typedef struct khaoz_gpu_device_desc {
    uint32_t size;
    uint32_t version;
    uint32_t validation;
    const char* adapter_name;
    khaoz_gpu_select_adapter select_adapter;
    void* selection_context;
    khaoz_gpu_validation_sink validation_sink;
    void* validation_context;
} khaoz_gpu_device_desc;

typedef struct khaoz_gpu_device_info {
    char adapter_name[256];
    uint32_t validation_armed;
    uint32_t validation_errors;
    uint32_t software_adapter;
    uint32_t device_lost;
} khaoz_gpu_device_info;

typedef struct khaoz_gpu_buffer_desc {
    uint32_t size;
    uint32_t version;
    uint32_t size_bytes;
    uint32_t usage;
} khaoz_gpu_buffer_desc;

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_create(const khaoz_gpu_device_desc* desc, khaoz_gpu_handle* device,
                                                          khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_describe(khaoz_gpu_handle device, khaoz_gpu_device_info* info,
                                                            khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_wait(khaoz_gpu_handle device, uint64_t timeout_ns,
                                                        uint32_t* completed, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_device_destroy(khaoz_gpu_handle device, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_buffer_create(khaoz_gpu_handle device, const khaoz_gpu_buffer_desc* desc,
                                                          khaoz_gpu_handle* buffer, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_create(khaoz_gpu_handle device, khaoz_gpu_handle* commands,
                                                            khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_fence_create(khaoz_gpu_handle device, khaoz_gpu_handle* fence,
                                                         khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_resource_destroy(khaoz_gpu_handle device, khaoz_gpu_handle resource,
                                                             khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_begin(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                           khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_end(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                         khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_update_buffer(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                                   khaoz_gpu_handle buffer, uint32_t offset,
                                                                   const void* data, uint32_t length,
                                                                   khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_commands_copy_buffer(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                                 khaoz_gpu_handle source, uint32_t source_offset,
                                                                 khaoz_gpu_handle target, uint32_t target_offset,
                                                                 uint32_t length, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_submit(khaoz_gpu_handle device, khaoz_gpu_handle commands,
                                                   const khaoz_gpu_handle* fences, uint32_t fence_count,
                                                   khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_fence_signaled(khaoz_gpu_handle device, khaoz_gpu_handle fence,
                                                           uint32_t* signaled, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_fence_reset(khaoz_gpu_handle device, khaoz_gpu_handle fence,
                                                        khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_buffer_update(khaoz_gpu_handle device, khaoz_gpu_handle buffer,
                                                          uint32_t offset, const void* data, uint32_t length,
                                                          khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_buffer_map(khaoz_gpu_handle device, khaoz_gpu_handle buffer, uint32_t mode,
                                                       void** data, khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_buffer_unmap(khaoz_gpu_handle device, khaoz_gpu_handle buffer,
                                                         khaoz_gpu_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_gpu_buffer_try_read(khaoz_gpu_handle device, khaoz_gpu_handle buffer,
                                                            khaoz_gpu_handle fence, uint32_t offset, void* data,
                                                            uint32_t length, uint32_t* completed,
                                                            khaoz_gpu_refusal* refusal);

#ifdef __cplusplus
}
#endif

#endif
