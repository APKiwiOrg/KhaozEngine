#pragma once

#include "khaoz/khaoz_tiles.h"
#include "worldstore_tokens.hpp"

namespace khaoz::worlddata::tiles {

template <class T> using detail_handle_table = token_table<T, token_kind::detail>;
template <class T> using collision_handle_table = token_table<T, token_kind::collision>;
template <class T> using clearance_plan_handle_table = token_table<T, token_kind::clearance_plan>;
template <class T> using clearance_result_handle_table = token_table<T, token_kind::clearance_result>;
template <class T> using block_handle_table = token_table<T, token_kind::layer>;

class block_share;
class live_map;
[[nodiscard]] khaoz_status acquire_live_map(khaoz_worldstore_token token, std::shared_ptr<live_map>& owner);
[[nodiscard]] khaoz_status export_block_share(const block_share& storage, khaoz_tiles_block_kind kind, uint32_t count,
                                              uint32_t text_units, khaoz_tiles_shared_block& out);

} // namespace khaoz::worlddata::tiles
