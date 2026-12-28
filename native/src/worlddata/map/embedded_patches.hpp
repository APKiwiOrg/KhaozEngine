#pragma once

#include "json_value.hpp"
#include "surface_patch.hpp"

#include <optional>
#include <vector>

namespace khaoz::worlddata::map {

/// Reads the patches of a whole-map file as MapSurfaceEmbedding does, in the order of the file.
[[nodiscard]] std::vector<surface_patch> read_embedded_patches(const std::optional<json_value>& patches);

} // namespace khaoz::worlddata::map
