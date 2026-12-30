#ifndef KHAOZ_MAP_H
#define KHAOZ_MAP_H

#include "khaoz_core.h"

#ifdef __cplusplus
extern "C" {
#endif

/* A document, a lease or the detail of a refusal. A token is never given twice, and zero is none. */
typedef uint64_t khaoz_map_token;

enum khaoz_map_source { KHAOZ_MAP_SOURCE_FOLDER = 0, KHAOZ_MAP_SOURCE_FILE = 1, KHAOZ_MAP_SOURCE_BYTES = 2 };

/* Text is UTF-8, a view is read during the call only. */
typedef struct khaoz_map_text {
    const uint8_t* bytes;
    uint64_t count;
} khaoz_map_text;

/* The content is the path of a folder or of a file, or the bytes of a map in one file. */
typedef struct khaoz_map_open_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_map_text content;
    uint32_t source;
    uint32_t reserved;
} khaoz_map_open_desc;

/* A call that refuses its map returns KHAOZ_OK with present set. The reason is the number of the managed */
/* MapDocumentRefusal. The detail is held until khaoz_map_release_refusal. Its record 0 is the refusal, and a check */
/* that collects gives its findings as the records after it, the first one again. */
typedef struct khaoz_map_refusal {
    uint32_t reason;
    uint32_t present;
    uint64_t records;
    khaoz_map_token detail;
} khaoz_map_refusal;

/* The bytes of a record, all numbers little-endian: its reason (uint32), the number of its fields (uint32) and the */
/* fields. A field is its kind (uint8), the length of its name (uint8), the length of its value (uint32), the name */
/* and the value. The names are those of native/src/worlddata/map/refusal_fields.inc. */
enum khaoz_map_field_kind {
    KHAOZ_MAP_FIELD_TEXT = 1,
    /* The first bytes of a longer text. */
    KHAOZ_MAP_FIELD_CUT_TEXT = 2,
    KHAOZ_MAP_FIELD_INTEGER = 3,
    KHAOZ_MAP_FIELD_NUMBER = 4,
    /* Slot x and slot z, then the text of the surface. */
    KHAOZ_MAP_FIELD_PATCH = 5,
    KHAOZ_MAP_FIELD_CUT_PATCH = 6,
    /* X, z and the denominator. */
    KHAOZ_MAP_FIELD_ADDRESS = 7,
    KHAOZ_MAP_FIELD_INTEGERS = 8,
    /* X, y, z, yaw and scale. */
    KHAOZ_MAP_FIELD_POSE = 9,
    /* Each text after its length (uint32). */
    KHAOZ_MAP_FIELD_TEXTS = 10
};

typedef struct khaoz_map_lease_info {
    khaoz_map_token lease;
    uint64_t generation;
} khaoz_map_lease_info;

typedef struct khaoz_map_digest {
    uint8_t bytes[32];
} khaoz_map_digest;

/* What a generation is. The snapshot is the digest in the managed SnapshotId, "doc:" for a map in one file and */
/* "manifest:" for a folder. */
typedef struct khaoz_map_facts {
    uint64_t generation;
    khaoz_map_digest snapshot;
    uint32_t tiles;
    uint32_t directory_pages;
    uint32_t surfaces;
    /* The patches inside a map in one file. */
    uint32_t patches;
    int32_t version;
    int32_t scheme_version;
    float tile_size;
    float sculpt_cell_size;
    uint32_t one_file;
    uint32_t reserved;
} khaoz_map_facts;

enum khaoz_map_digest_kind {
    /* MapDocumentHash.OfManifest */
    KHAOZ_MAP_DIGEST_MANIFEST = 0,
    /* The native root, kemap/native-root/2. */
    KHAOZ_MAP_DIGEST_ROOT = 1,
    /* MapDocumentHash.OfWorld */
    KHAOZ_MAP_DIGEST_WORLD = 2,
    /* MapAuthoredIdentityV2. It reads every file of the map. The identity options belong to it alone. */
    KHAOZ_MAP_DIGEST_IDENTITY = 3
};

typedef struct khaoz_map_digest_desc {
    uint32_t byte_size;
    uint32_t abi_version;
    uint32_t kind;
    int32_t resolver_version;
    khaoz_map_text closure;
    /* Absent when bytes is null. */
    khaoz_map_text builder_id;
    khaoz_map_text options_hash;
    int32_t builder_version;
    uint32_t reserved;
} khaoz_map_digest_desc;

/* Present is zero for a root that the checks of the whole document would refuse, which has no digest. */
typedef struct khaoz_map_digest_result {
    khaoz_map_digest digest;
    uint32_t present;
    uint32_t reserved;
} khaoz_map_digest_result;

/* The hash as the root names it, at an offset of the text buffer. */
typedef struct khaoz_map_tile_row {
    int32_t x;
    int32_t z;
    uint32_t hash_offset;
    uint32_t hash_bytes;
} khaoz_map_tile_row;

typedef struct khaoz_map_tile_buffers {
    uint32_t byte_size;
    uint32_t abi_version;
    khaoz_map_tile_row* rows;
    uint8_t* text;
    uint32_t row_capacity;
    uint32_t text_capacity;
} khaoz_map_tile_buffers;

typedef struct khaoz_map_tile_counts {
    uint32_t rows;
    uint32_t text;
} khaoz_map_tile_counts;

/* Reads the root of a map. The checks of the whole document stay with the managed reader. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_map_open(const khaoz_map_open_desc* desc, khaoz_map_token* document,
                                                 khaoz_map_refusal* refusal);
/* A lease answers the same after its document is closed. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_map_close(khaoz_map_token document);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_map_lease_current(khaoz_map_token document, khaoz_map_lease_info* info);
/* Reads the file again and leases what is then current. The same bytes keep the generation, and so does a refusal, */
/* which leases nothing. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_map_reload(khaoz_map_token document, khaoz_map_lease_info* info,
                                                   khaoz_map_refusal* refusal);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_map_release_lease(khaoz_map_token lease);

KHAOZ_API khaoz_status KHAOZ_CALL khaoz_map_read_facts(khaoz_map_token lease, khaoz_map_facts* facts);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_map_read_digest(khaoz_map_token lease, const khaoz_map_digest_desc* desc,
                                                        khaoz_map_digest_result* result, khaoz_map_refusal* refusal);
/* The tiles in the order of z and then x. A short buffer gives the counts that are needed and is left as it was. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_map_read_tiles(khaoz_map_token lease, const khaoz_map_tile_buffers* buffers,
                                                       khaoz_map_tile_counts* counts);

/* A short buffer gives the bytes that are needed and is left as it was. */
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_map_read_refusal(khaoz_map_token detail, uint64_t record, uint8_t* dst,
                                                         uint32_t capacity, uint32_t* required);
KHAOZ_API khaoz_status KHAOZ_CALL khaoz_map_release_refusal(khaoz_map_token detail);

#ifdef __cplusplus
}
#endif

#endif
