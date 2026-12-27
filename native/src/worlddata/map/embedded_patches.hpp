#pragma once

#include "json_value.hpp"

#include <optional>

namespace khaoz::worlddata::map {

/// MapSurfaceEmbedding.Read without the patch codec. Returns true when the file holds patches.
bool check_embedded_patches(const std::optional<json_value>& patches);

} // namespace khaoz::worlddata::map
