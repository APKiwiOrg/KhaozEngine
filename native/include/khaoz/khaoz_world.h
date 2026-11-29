#ifndef KHAOZ_WORLD_H
#define KHAOZ_WORLD_H

#include "khaoz_core.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef uint64_t khaoz_token;

enum khaoz_worker_mode { KHAOZ_WORKER_SINGLE = 0, KHAOZ_WORKER_POOL = 1 };

enum khaoz_operation_tag { KHAOZ_OP_ADD_STATIC_BOX = 1, KHAOZ_OP_REMOVE_STATIC = 2 };

enum khaoz_record_kind { KHAOZ_RECORD_BODY = 1, KHAOZ_RECORD_CONTACT = 2 };

typedef struct khaoz_vec3 {
    float x;
    float y;
    float z;
} khaoz_vec3;

typedef struct khaoz_quat {
    float x;
    float y;
    float z;
    float w;
} khaoz_quat;

typedef struct khaoz_pose {
    khaoz_vec3 position;
    khaoz_quat orientation;
} khaoz_pose;

typedef struct khaoz_world_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_vec3 gravity;
    uint32_t body_capacity;
    uint32_t pair_capacity;
    uint32_t contact_capacity;
    uint32_t scratch_capacity;
    uint32_t worker_mode;
} khaoz_world_desc;

typedef struct khaoz_operation {
    uint32_t tag;
    uint32_t payload_offset;
    uint32_t payload_size;
} khaoz_operation;

/* Exactly one of token and the one-based index of an earlier create must be nonzero. */
typedef struct khaoz_reference {
    khaoz_token token;
    uint32_t operation_plus_one;
    uint32_t reserved;
} khaoz_reference;

typedef struct khaoz_static_box {
    uint64_t logical_id;
    khaoz_vec3 half_extents;
    khaoz_pose pose;
    float friction;
    float restitution;
} khaoz_static_box;

typedef struct khaoz_remove_static {
    khaoz_reference body;
    uint64_t logical_id;
} khaoz_remove_static;

typedef struct khaoz_operation_result {
    khaoz_token token;
    uint64_t logical_id;
} khaoz_operation_result;

/* Inputs are borrowed for the call. Results have one entry per operation and are written only on success. */
typedef struct khaoz_batch_view {
    const khaoz_operation* operations;
    const void* payload;
    khaoz_operation_result* results;
    uint32_t operation_count;
    uint32_t payload_size;
    uint32_t result_capacity;
} khaoz_batch_view;

/* A UINT32_MAX index means no operation. Reason is area-specific and zero when no detail is available. */
typedef struct khaoz_operation_error {
    uint64_t logical_id;
    khaoz_token token;
    uint32_t operation_index;
    uint32_t reason;
} khaoz_operation_error;

typedef struct khaoz_counts {
    uint32_t written;
    uint32_t required;
} khaoz_counts;

typedef struct khaoz_body_record {
    uint64_t logical_id;
    khaoz_pose pose;
    khaoz_vec3 linear_velocity;
    khaoz_vec3 angular_velocity;
    uint32_t sleeping;
} khaoz_body_record;

/* One row per witness pair. The normal points from body_a toward body_b. */
typedef struct khaoz_contact_record {
    uint64_t body_a;
    uint64_t body_b;
    uint32_t feature_a;
    uint32_t feature_b;
    khaoz_vec3 normal;
    khaoz_vec3 witness_a;
    khaoz_vec3 witness_b;
    float penetration;
    uint32_t point_count;
    uint32_t reserved;
} khaoz_contact_record;

enum khaoz_cost_flag {
    KHAOZ_COST_DETERMINISTIC = 1,
    KHAOZ_COST_PRECISE = 2,
    KHAOZ_COST_SSE2 = 4,
    KHAOZ_COST_NEON = 8,
    KHAOZ_COST_RELEASE = 16,
    KHAOZ_COST_INSTRUMENTED = 32
};

enum khaoz_cost_metric {
    KHAOZ_COST_UPDATE_CALLS,
    KHAOZ_COST_CAPTURE_CALLS,
    KHAOZ_COST_COPY_CALLS,
    KHAOZ_COST_PUBLISH_CALLS,
    KHAOZ_COST_UPDATE_NS,
    KHAOZ_COST_CAPTURE_NS,
    KHAOZ_COST_COPY_NS,
    KHAOZ_COST_PUBLISH_NS,
    KHAOZ_COST_WORKER_NS,
    KHAOZ_COST_WORKER_WINDOWS,
    KHAOZ_COST_SOLVER_ALLOCS,
    KHAOZ_COST_SOLVER_BYTES,
    KHAOZ_COST_BRIDGE_ALLOCS,
    KHAOZ_COST_BRIDGE_BYTES,
    KHAOZ_COST_ARENA_REQUESTS,
    KHAOZ_COST_ARENA_BYTES,
    KHAOZ_COST_COOK_CALLS,
    KHAOZ_COST_COOK_NS,
    KHAOZ_COST_CLOTH_MATERIAL,
    KHAOZ_COST_CLOTH_CONTACT,
    KHAOZ_COST_VENDOR_COLLISION,
    KHAOZ_COST_VENDOR_SOLVE,
    KHAOZ_COST_WORKER_COLLISION,
    KHAOZ_COST_WORKER_SOLVE,
    KHAOZ_COST_WORKER_COLLISION_CPU_NS,
    KHAOZ_COST_WORKER_SOLVE_CPU_NS,
    KHAOZ_COST_WORKER_CPU_MISSES,
    KHAOZ_COST_COUNT
};

KHAOZ_API uint32_t KHAOZ_CALL khaoz_physics_cost_flags(void);
/* Returns the source SHA length. A short buffer stays untouched. */
KHAOZ_API uint32_t KHAOZ_CALL khaoz_physics_cost_source(uint8_t* dst, uint32_t cap);
/* Returns the database digest length. A short buffer stays untouched. */
KHAOZ_API uint32_t KHAOZ_CALL khaoz_physics_cost_database(uint8_t* dst, uint32_t cap);
/* One scope per calling thread. Count-only scopes never read clocks. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_cost_begin(uint32_t timed);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_cost_end(uint64_t* values, uint32_t cap);
/* Return the previous phase. Set -1 idle, 0 material, 1 contact, 2 surface, 3 draw, 4 transport or 5 unattributed. */
typedef int32_t(KHAOZ_CALL* khaoz_cloth_cost_observer)(int32_t phase);
/* Borrows a caller-thread observer until replaced or cleared. Each invocation preserves the solver FP environment. */
KHAOZ_API void KHAOZ_CALL khaoz_physics_cost_cloth_observer(khaoz_cloth_cost_observer observer);

/* Right-handed Y-up SI coordinates with XYZW quaternions. Zero tokens are invalid. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_world_create(const khaoz_world_desc* desc, khaoz_token* world);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_world_destroy(khaoz_token world);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_apply(khaoz_token world, const khaoz_batch_view* batch,
                                                      khaoz_operation_error* error);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_step_prepare(khaoz_token world, float dt, uint32_t collision_steps,
                                                             uint64_t* pending);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_publish(khaoz_token world, uint64_t pending, uint32_t accept,
                                                        uint64_t* completed);
/* Cap is in records. A short read leaves dst untouched. Only the preparing thread may read a pending tick. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_read(khaoz_token world, uint64_t tick, uint32_t record_kind, void* dst,
                                                     uint32_t cap, khaoz_counts* counts);

#ifdef __cplusplus
}
#endif

#endif
