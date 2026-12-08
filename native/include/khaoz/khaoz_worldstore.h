#ifndef KHAOZ_WORLDSTORE_H
#define KHAOZ_WORLDSTORE_H

#include "khaoz_core.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef uint64_t khaoz_worldstore_token;

typedef struct khaoz_worldstore_document_desc {
    uint32_t byte_size;
    uint32_t abi_version;
} khaoz_worldstore_document_desc;

typedef struct khaoz_worldstore_lease_info {
    khaoz_worldstore_token lease;
    uint64_t generation;
} khaoz_worldstore_lease_info;

typedef struct khaoz_worldstore_block_key {
    uint16_t area;
    uint16_t kind;
    int32_t x;
    int32_t z;
    uint32_t index;
} khaoz_worldstore_block_key;

enum khaoz_worldstore_change_kind {
    KHAOZ_WORLDSTORE_ADDED = 0,
    KHAOZ_WORLDSTORE_CHANGED = 1,
    KHAOZ_WORLDSTORE_REMOVED = 2
};

enum khaoz_worldstore_change_cause { KHAOZ_WORLDSTORE_EDIT = 0, KHAOZ_WORLDSTORE_RESIDENCY = 1 };

typedef struct khaoz_worldstore_change {
    khaoz_worldstore_block_key key;
    uint64_t generation;
    uint8_t kind;
    uint8_t cause;
    uint8_t reserved[6];
} khaoz_worldstore_change;

typedef struct khaoz_worldstore_change_counts {
    uint32_t written;
    uint32_t required;
} khaoz_worldstore_change_counts;

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_worldstore_create_document(const khaoz_worldstore_document_desc* desc,
                                                                   khaoz_worldstore_token* document);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_worldstore_destroy_document(khaoz_worldstore_token document);
/* A successful lease retains its version after the document is destroyed. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_worldstore_lease_current(khaoz_worldstore_token document,
                                                                 khaoz_worldstore_lease_info* info);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_worldstore_release_lease(khaoz_worldstore_token lease);
/* Requires two leases of one document. A short read reports the required row count and leaves dst untouched. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_worldstore_read_changes(khaoz_worldstore_token from_lease,
                                                                khaoz_worldstore_token to_lease,
                                                                khaoz_worldstore_change* dst, uint32_t cap,
                                                                khaoz_worldstore_change_counts* counts);

#ifdef __cplusplus
}
#endif

#endif
