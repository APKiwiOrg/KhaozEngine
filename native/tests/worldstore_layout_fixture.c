#include "khaoz/khaoz_abi_version.h"
#include "khaoz/khaoz_worldstore.h"

#include <stddef.h>

_Static_assert(sizeof(khaoz_worldstore_token) == 8, "worldstore token width");
_Static_assert(sizeof(khaoz_worldstore_document_desc) == 8, "document descriptor size");
_Static_assert(offsetof(khaoz_worldstore_document_desc, abi_version) == 4, "document ABI version offset");
_Static_assert(sizeof(khaoz_worldstore_lease_info) == 16, "lease info size");
_Static_assert(offsetof(khaoz_worldstore_lease_info, generation) == 8, "lease generation offset");
_Static_assert(sizeof(khaoz_worldstore_block_key) == 16, "block key size");
_Static_assert(offsetof(khaoz_worldstore_block_key, kind) == 2, "block kind offset");
_Static_assert(offsetof(khaoz_worldstore_block_key, x) == 4, "block x offset");
_Static_assert(offsetof(khaoz_worldstore_block_key, z) == 8, "block z offset");
_Static_assert(offsetof(khaoz_worldstore_block_key, index) == 12, "block index offset");
_Static_assert(sizeof(khaoz_worldstore_change) == 32, "change row size");
_Static_assert(offsetof(khaoz_worldstore_change, generation) == 16, "change generation offset");
_Static_assert(offsetof(khaoz_worldstore_change, kind) == 24, "change kind offset");
_Static_assert(offsetof(khaoz_worldstore_change, cause) == 25, "change cause offset");
_Static_assert(offsetof(khaoz_worldstore_change, reserved) == 26, "change reserved offset");
_Static_assert(sizeof(khaoz_worldstore_change_counts) == 8, "change counts size");
_Static_assert(offsetof(khaoz_worldstore_change_counts, required) == 4, "required row count offset");

int main(void) { return khaoz_native_abi_version() != KHAOZ_NATIVE_ABI_VERSION; }
