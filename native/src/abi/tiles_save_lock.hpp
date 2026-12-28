#pragma once

#include "khaoz/khaoz_tiles.h"

#include <memory>

namespace khaoz::worlddata::tiles {

struct manifest;
struct save_disk_manifest;

[[nodiscard]] khaoz_status release_save_lock(khaoz_worldstore_token token);
[[nodiscard]] khaoz_status store_save_world(const save_disk_manifest& world, khaoz_worldstore_token& token);
[[nodiscard]] khaoz_status recover_save_world(khaoz_worldstore_token token, const khaoz_tiles_file_revision& revision,
                                              khaoz_tiles_folder_id folder, std::unique_ptr<manifest>& decoded);
[[nodiscard]] khaoz_status read_save_receipt(khaoz_worldstore_token token, uint8_t* destination, uint32_t capacity,
                                             uint32_t& required);

} // namespace khaoz::worlddata::tiles
