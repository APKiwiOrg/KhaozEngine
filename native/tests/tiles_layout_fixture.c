#include "khaoz/khaoz_tiles.h"

#include <stddef.h>

#define CHECK_LAYOUT(type, size, alignment)                                                                            \
    _Static_assert(sizeof(type) == (size) && _Alignof(type) == (alignment), #type " layout")
#define CHECK_OFFSET(type, member, offset) _Static_assert(offsetof(type, member) == (offset), #member " offset")

CHECK_LAYOUT(khaoz_tiles_byte_view, 24, 8);
CHECK_OFFSET(khaoz_tiles_byte_view, byte_size, 0);
CHECK_OFFSET(khaoz_tiles_byte_view, abi_version, 4);
CHECK_OFFSET(khaoz_tiles_byte_view, bytes, 8);
CHECK_OFFSET(khaoz_tiles_byte_view, count, 16);
CHECK_OFFSET(khaoz_tiles_byte_view, reserved, 20);
CHECK_LAYOUT(khaoz_tiles_digest256, 32, 1);
CHECK_OFFSET(khaoz_tiles_digest256, bytes, 0);
CHECK_LAYOUT(khaoz_tiles_refusal, 48, 8);
CHECK_OFFSET(khaoz_tiles_refusal, present, 0);
CHECK_OFFSET(khaoz_tiles_refusal, family, 1);
CHECK_OFFSET(khaoz_tiles_refusal, has_reason, 2);
CHECK_OFFSET(khaoz_tiles_refusal, reserved, 3);
CHECK_OFFSET(khaoz_tiles_refusal, reason, 4);
CHECK_OFFSET(khaoz_tiles_refusal, scalar_presence, 8);
CHECK_OFFSET(khaoz_tiles_refusal, rx, 16);
CHECK_OFFSET(khaoz_tiles_refusal, rz, 20);
CHECK_OFFSET(khaoz_tiles_refusal, plane, 24);
CHECK_OFFSET(khaoz_tiles_refusal, reserved2, 28);
CHECK_OFFSET(khaoz_tiles_refusal, object_id, 32);
CHECK_OFFSET(khaoz_tiles_refusal, detail, 40);

_Static_assert(KHAOZ_TILES_FAMILY_WORLD == 1 && KHAOZ_TILES_FAMILY_FOLIAGE == 2 && KHAOZ_TILES_FAMILY_CLEARANCE == 3 &&
                   KHAOZ_TILES_FAMILY_ADMISSION == 4 && KHAOZ_TILES_FAMILY_INPUT_CONTRACT == 5,
               "refusal family tags");
_Static_assert(KHAOZ_TILES_HAS_REGION == 1 && KHAOZ_TILES_HAS_PLANE == 2 && KHAOZ_TILES_HAS_OBJECT_ID == 4,
               "scalar presence bits");
_Static_assert(KHAOZ_TILES_REASON_REGION_MISSING == 0 &&
                   KHAOZ_TILES_REASON_GROUND_MATERIAL_ANTI_TILING_UNDEFINED == 145,
               "reason range");
_Static_assert(KHAOZ_TILES_FIELD_SOURCE == 1 && KHAOZ_TILES_FIELD_FIELD == 2 && KHAOZ_TILES_FIELD_EXPECTED_HASH == 3 &&
                   KHAOZ_TILES_FIELD_ACTUAL_HASH == 4 && KHAOZ_TILES_FIELD_FIRST_SOURCE == 5 &&
                   KHAOZ_TILES_FIELD_SCHEMA_FIELDS == 6 && KHAOZ_TILES_FIELD_SCHEMA_FINDINGS == 7 &&
                   KHAOZ_TILES_FIELD_INNER_CAUSE == 8 && KHAOZ_TILES_FIELD_FOLIAGE_EXPECTED_COUNT == 101,
               "detail field tags");
_Static_assert(KHAOZ_TILES_WIRE_BOOL == 1 && KHAOZ_TILES_WIRE_U16 == 3 && KHAOZ_TILES_WIRE_I32 == 7 &&
                   KHAOZ_TILES_WIRE_I64 == 8 && KHAOZ_TILES_WIRE_F32 == 9 && KHAOZ_TILES_WIRE_UTF8 == 11 &&
                   KHAOZ_TILES_WIRE_BYTES == 12 && KHAOZ_TILES_WIRE_ROWS == 15 && KHAOZ_TILES_WIRE_RAW_UTF16_LE == 16 &&
                   KHAOZ_TILES_WIRE_REGION_COORD == 17 && KHAOZ_TILES_WIRE_TILE_COORD == 18,
               "detail wire types");

int main(void) {
    const khaoz_tiles_refusal refusal = {.present = 1, .family = KHAOZ_TILES_FAMILY_WORLD, .has_reason = 1};
    const khaoz_tiles_refusal absent = {0};
    return khaoz_native_abi_version() != KHAOZ_NATIVE_ABI_VERSION || refusal.present != 1 || refusal.has_reason != 1 ||
           refusal.reason != KHAOZ_TILES_REASON_REGION_MISSING || absent.present != 0 || absent.has_reason != 0;
}
