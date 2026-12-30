#pragma once

#include "khaoz/khaoz_core.h"
#include "model_vertex.hpp"

#include <cstdint>
#include <span>
#include <vector>

namespace khaoz::render::producers {

/// One outline normal per vertex, as the model upload builds them.
[[nodiscard]] khaoz_status build_outline_normals(std::span<const model_vertex> vertices,
                                                 std::span<const std::uint32_t> indices, std::vector<xyz>& into);

} // namespace khaoz::render::producers
