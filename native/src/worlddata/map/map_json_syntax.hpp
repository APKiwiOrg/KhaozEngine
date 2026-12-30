#pragma once

#include "json_spans.hpp"

#include <string_view>

namespace khaoz::worlddata::map {

/// Checks JSON text, reports an authored line and byte position, and gives what later passes can step over.
[[nodiscard]] json_spans check_map_json_syntax(std::string_view text, bool strict = false);

} // namespace khaoz::worlddata::map
