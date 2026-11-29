#ifndef KHAOZ_CHECKPOINT_H
#define KHAOZ_CHECKPOINT_H

#include "khaoz_world.h"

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
    KHAOZ_CHECKPOINT_SAVE_FAILED = 6
};

/* Copies an exact-build checkpoint between steps. A short span is untouched and counts.required is in bytes. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_checkpoint_read(khaoz_token world, uint8_t* dst, uint32_t cap,
                                                                khaoz_counts* counts);
/* Accepts checkpoints emitted by this build. Failure always leaves restored_world zero. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_checkpoint_restore(const uint8_t* data, uint32_t len,
                                                                   khaoz_token* restored_world);
/* Structured reason from the calling thread's most recent checkpoint read, restore or rebind. */
KHAOZ_API uint32_t KHAOZ_CALL khaoz_physics_checkpoint_failure(void);
/* Rebinds a recorded body, shape or constraint handle whose restored object is still live. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_checkpoint_rebind(khaoz_token world, khaoz_token source,
                                                                  khaoz_token* rebound);

/* Copies a portable named scalar stream of live solver settings. Counts are in bytes. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_physics_trace_settings(khaoz_token world, uint8_t* dst, uint32_t cap,
                                                               khaoz_counts* counts);

#ifdef __cplusplus
}
#endif

#endif
