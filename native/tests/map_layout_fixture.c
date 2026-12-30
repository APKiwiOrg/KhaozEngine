#include "khaoz/khaoz_abi_version.h"
#include "khaoz/khaoz_map.h"

#include <stddef.h>

_Static_assert(sizeof(khaoz_map_token) == 8, "map token width");
_Static_assert(sizeof(khaoz_map_text) == 16, "text size");
_Static_assert(offsetof(khaoz_map_text, count) == 8, "text count offset");
_Static_assert(sizeof(khaoz_map_open_desc) == 32, "open descriptor size");
_Static_assert(offsetof(khaoz_map_open_desc, abi_version) == 4, "open ABI version offset");
_Static_assert(offsetof(khaoz_map_open_desc, content) == 8, "open content offset");
_Static_assert(offsetof(khaoz_map_open_desc, source) == 24, "open source offset");
_Static_assert(offsetof(khaoz_map_open_desc, reserved) == 28, "open reserved offset");
_Static_assert(sizeof(khaoz_map_refusal) == 24, "refusal size");
_Static_assert(offsetof(khaoz_map_refusal, present) == 4, "refusal presence offset");
_Static_assert(offsetof(khaoz_map_refusal, records) == 8, "refusal record count offset");
_Static_assert(offsetof(khaoz_map_refusal, detail) == 16, "refusal detail offset");
_Static_assert(sizeof(khaoz_map_lease_info) == 16, "lease info size");
_Static_assert(offsetof(khaoz_map_lease_info, generation) == 8, "lease generation offset");
_Static_assert(sizeof(khaoz_map_digest) == 32, "digest size");
_Static_assert(sizeof(khaoz_map_facts) == 80, "facts size");
_Static_assert(offsetof(khaoz_map_facts, snapshot) == 8, "facts snapshot offset");
_Static_assert(offsetof(khaoz_map_facts, tiles) == 40, "facts tile count offset");
_Static_assert(offsetof(khaoz_map_facts, directory_pages) == 44, "facts page count offset");
_Static_assert(offsetof(khaoz_map_facts, surfaces) == 48, "facts surface count offset");
_Static_assert(offsetof(khaoz_map_facts, patches) == 52, "facts patch count offset");
_Static_assert(offsetof(khaoz_map_facts, version) == 56, "facts version offset");
_Static_assert(offsetof(khaoz_map_facts, scheme_version) == 60, "facts scheme version offset");
_Static_assert(offsetof(khaoz_map_facts, tile_size) == 64, "facts tile size offset");
_Static_assert(offsetof(khaoz_map_facts, sculpt_cell_size) == 68, "facts sculpt cell size offset");
_Static_assert(offsetof(khaoz_map_facts, one_file) == 72, "facts one-file offset");
_Static_assert(offsetof(khaoz_map_facts, reserved) == 76, "facts reserved offset");
_Static_assert(sizeof(khaoz_map_digest_desc) == 72, "digest descriptor size");
_Static_assert(offsetof(khaoz_map_digest_desc, kind) == 8, "digest kind offset");
_Static_assert(offsetof(khaoz_map_digest_desc, resolver_version) == 12, "digest resolver version offset");
_Static_assert(offsetof(khaoz_map_digest_desc, closure) == 16, "digest closure offset");
_Static_assert(offsetof(khaoz_map_digest_desc, builder_id) == 32, "digest builder id offset");
_Static_assert(offsetof(khaoz_map_digest_desc, options_hash) == 48, "digest options hash offset");
_Static_assert(offsetof(khaoz_map_digest_desc, builder_version) == 64, "digest builder version offset");
_Static_assert(offsetof(khaoz_map_digest_desc, reserved) == 68, "digest reserved offset");
_Static_assert(sizeof(khaoz_map_digest_result) == 40, "digest result size");
_Static_assert(offsetof(khaoz_map_digest_result, present) == 32, "digest presence offset");
_Static_assert(offsetof(khaoz_map_digest_result, reserved) == 36, "digest result reserved offset");
_Static_assert(sizeof(khaoz_map_tile_row) == 16, "tile row size");
_Static_assert(offsetof(khaoz_map_tile_row, z) == 4, "tile z offset");
_Static_assert(offsetof(khaoz_map_tile_row, hash_offset) == 8, "tile hash offset");
_Static_assert(offsetof(khaoz_map_tile_row, hash_bytes) == 12, "tile hash size offset");
_Static_assert(sizeof(khaoz_map_tile_buffers) == 32, "tile buffers size");
_Static_assert(offsetof(khaoz_map_tile_buffers, rows) == 8, "tile rows offset");
_Static_assert(offsetof(khaoz_map_tile_buffers, text) == 16, "tile text offset");
_Static_assert(offsetof(khaoz_map_tile_buffers, row_capacity) == 24, "tile row capacity offset");
_Static_assert(offsetof(khaoz_map_tile_buffers, text_capacity) == 28, "tile text capacity offset");
_Static_assert(sizeof(khaoz_map_tile_counts) == 8, "tile counts size");
_Static_assert(offsetof(khaoz_map_tile_counts, text) == 4, "tile text count offset");

int main(void) { return khaoz_native_abi_version() != KHAOZ_NATIVE_ABI_VERSION; }
