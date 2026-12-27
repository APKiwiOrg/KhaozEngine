#pragma once

#include <string_view>

namespace khaoz::worlddata::map {

/// Checks JSON text and reports an authored line and byte position.
void check_map_json_syntax(std::string_view text);

} // namespace khaoz::worlddata::map
