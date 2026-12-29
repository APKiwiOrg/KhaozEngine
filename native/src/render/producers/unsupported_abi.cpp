#include "khaoz/khaoz_producers.h"

// The doors of a library without the world data domain.
khaoz_status KHAOZ_CALL khaoz_producers_terrain_chunk(khaoz_worldstore_token, const khaoz_producers_terrain_chunk_desc*,
                                                      const khaoz_producers_terrain_chunk_buffers*,
                                                      khaoz_producers_terrain_chunk_result*) {
    return KHAOZ_ERROR_UNSUPPORTED;
}
