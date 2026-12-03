#ifndef KHAOZ_CHECKPOINT_H
#define KHAOZ_CHECKPOINT_H

#include "khaoz_shapes.h"

#ifdef __cplusplus
extern "C" {
#endif

enum khaoz_checkpoint_failure_reason {
    KHAOZ_CHECKPOINT_NONE = 0,
    KHAOZ_CHECKPOINT_WRONG_BUILD = 1,
    KHAOZ_CHECKPOINT_WRONG_SCHEMA = 2,
    KHAOZ_CHECKPOINT_TRUNCATED = 3,
    KHAOZ_CHECKPOINT_CORRUPT = 4,
    KHAOZ_CHECKPOINT_SOURCE_NOT_CAPTURED = 5,
    KHAOZ_CHECKPOINT_SAVE_FAILED = 6,
    KHAOZ_CHECKPOINT_FOREIGN_SOURCE = 7,
    KHAOZ_CHECKPOINT_RESTORED_OBJECT_REMOVED = 8
};

/* Copies an exact-build checkpoint between steps. A short span is untouched and counts.required is in bytes. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_checkpoint_read(khaoz_token world, uint8_t* dst, uint32_t cap,
                                                                khaoz_counts* counts);
/* Restore only trusted snapshots emitted by this build. Keep untrusted network, content and save data out. */
/* Build and checksum checks detect incompatibility and corruption. Callers establish provenance. */
/* Failure leaves restored_world zero. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_checkpoint_restore(const uint8_t* data, uint32_t len,
                                                                   khaoz_token* restored_world);
/* Structured reason from the calling thread's most recent checkpoint read, restore or rebind. */
KHAOZ_API uint32_t KHAOZ_CALL khaoz_physics_checkpoint_failure(void);
/* Rebinds a recorded body, shape or constraint handle whose restored object is still live. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_checkpoint_rebind(khaoz_token world, khaoz_token source,
                                                                  khaoz_token* rebound);

typedef struct khaoz_checkpoint_body_binding {
    khaoz_token body;
    khaoz_token shape;
    uint64_t logical_id;
    uint32_t mobility;
} khaoz_checkpoint_body_binding;

/* Validates the rebound body, shape, logical ID and mobility against the restored world's live association. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_checkpoint_validate_body(khaoz_token world,
                                                                         const khaoz_checkpoint_body_binding* binding);

enum khaoz_checkpoint_shape_record {
    KHAOZ_CHECKPOINT_SHAPE_LEAF = 1,
    KHAOZ_CHECKPOINT_SHAPE_VERTEX = 2,
    KHAOZ_CHECKPOINT_SHAPE_INDEX = 3
};

/* Copies authored khaoz_shape_leaf_desc, khaoz_vec3 or uint32_t rows of a live restored shape. */
/* cap and counts.required count records. A short read writes nothing and leaves the destination untouched. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_checkpoint_shape(khaoz_token world, khaoz_token shape, uint32_t kind,
                                                                 void* dst, uint32_t cap, khaoz_counts* counts);

#define KHAOZ_TRACE_SCHEMA_VERSION 2u

typedef struct khaoz_trace_scalar_header {
    uint64_t value_bits;
    uint32_t name_bytes;
    uint32_t reserved;
} khaoz_trace_scalar_header;

/* Schema 2 is a little-endian uint32_t followed by scalar headers and their names. Counts are in bytes. */
/* Degrees of freedom, spring modes and motor states use named zero-or-one scalar values. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_trace_settings(khaoz_token world, uint8_t* dst, uint32_t cap,
                                                               khaoz_counts* counts);

#ifdef __cplusplus
}
#endif

#endif
