#pragma once

#include "worldstore_tokens.hpp"

namespace khaoz::worlddata::tiles {

template <class T> using detail_handle_table = token_table<T, token_kind::detail>;
template <class T> using collision_handle_table = token_table<T, token_kind::collision>;
template <class T> using clearance_plan_handle_table = token_table<T, token_kind::clearance_plan>;
template <class T> using clearance_result_handle_table = token_table<T, token_kind::clearance_result>;
template <class T> using layer_handle_table = token_table<T, token_kind::layer>;

} // namespace khaoz::worlddata::tiles
