#pragma once

#include "abi/tiles_outputs.hpp"
#include "khaoz/khaoz_nav.h"

namespace khaoz::worlddata::nav {

using tiles::output_range;
using tiles::valid_span;

[[nodiscard]] bool valid_body(const khaoz_nav_body& body) noexcept;
[[nodiscard]] bool valid_columns(const khaoz_nav_columns& columns, output_range output) noexcept;
[[nodiscard]] bool valid_map_spans(const khaoz_nav_map_desc& input, output_range output) noexcept;

} // namespace khaoz::worlddata::nav
