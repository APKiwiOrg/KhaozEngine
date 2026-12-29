#pragma once

#include "accessor_layout.hpp"
#include "accessor_scans.hpp"
#include "node_checks.hpp"
#include "tables.hpp"

#include <span>

// Skins and the samplers of animations.
namespace khaoz::render::gltf {

void check_skins(std::span<const skin_row> skins, std::span<const checked_accessor> accessors,
                 std::span<const checked_view> views, const node_forest& forest, accessor_scans& scans);

void check_samplers(std::span<const animation_sampler_row> samplers, std::span<const checked_accessor> accessors,
                    std::span<const checked_view> views);

} // namespace khaoz::render::gltf
