#pragma once

#include "prefab_write.hpp"

namespace khaoz::worlddata::tiles {

[[nodiscard]] khaoz_status save_prefab_file(std::u16string_view path, const prefab& value,
                                            khaoz_tiles_save_reply& reply);

} // namespace khaoz::worlddata::tiles
