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

khaoz_status KHAOZ_CALL khaoz_producers_tile_interiors_generation(khaoz_worldstore_token,
                                                                  const khaoz_tiles_read_context*,
                                                                  khaoz_producers_interiors_state*) {
    return KHAOZ_ERROR_UNSUPPORTED;
}

khaoz_status KHAOZ_CALL khaoz_producers_tile_interiors_meshes(khaoz_worldstore_token, const khaoz_tiles_read_context*,
                                                              const khaoz_producers_interior_meshes_buffers*,
                                                              khaoz_producers_interior_meshes_result*) {
    return KHAOZ_ERROR_UNSUPPORTED;
}

khaoz_status KHAOZ_CALL khaoz_producers_tile_interiors(khaoz_worldstore_token,
                                                       const khaoz_producers_tile_interiors_desc*,
                                                       const khaoz_producers_tile_interiors_buffers*,
                                                       khaoz_producers_tile_interiors_result*) {
    return KHAOZ_ERROR_UNSUPPORTED;
}

khaoz_status KHAOZ_CALL khaoz_producers_ground_cover(khaoz_worldstore_token, const khaoz_producers_ground_cover_desc*,
                                                     const khaoz_producers_ground_cover_buffers*,
                                                     khaoz_producers_ground_cover_result*) {
    return KHAOZ_ERROR_UNSUPPORTED;
}
