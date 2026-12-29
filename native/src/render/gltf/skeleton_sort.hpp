#pragma once

#include <cstdint>
#include <span>

namespace khaoz::render::gltf {

void sort_skeleton_nodes(std::span<std::uint32_t> nodes, std::span<const std::uint16_t> depth) noexcept;

} // namespace khaoz::render::gltf
