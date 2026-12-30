#include "khaoz/khaoz_producers.h"

// The doors of a library without the world data domain.
khaoz_status KHAOZ_CALL khaoz_producers_terrain_chunk(khaoz_worldstore_token, const khaoz_producers_terrain_chunk_desc*,
                                                      const khaoz_producers_terrain_chunk_buffers*,
                                                      khaoz_producers_terrain_chunk_result*) {
    return KHAOZ_ERROR_UNSUPPORTED;
}

khaoz_status KHAOZ_CALL khaoz_producers_tile_ground(khaoz_worldstore_token, const khaoz_producers_tile_ground_desc*,
                                                    const khaoz_producers_tile_ground_buffers*,
                                                    khaoz_producers_tile_ground_result*) {
    return KHAOZ_ERROR_UNSUPPORTED;
}

khaoz_status KHAOZ_CALL khaoz_producers_ground_cover(khaoz_worldstore_token, const khaoz_producers_ground_cover_desc*,
                                                     const khaoz_producers_ground_cover_buffers*,
                                                     khaoz_producers_ground_cover_result*) {
    return KHAOZ_ERROR_UNSUPPORTED;
}
