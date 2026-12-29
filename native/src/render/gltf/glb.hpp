#pragma once

#include "byte_view.hpp"

#include <cstddef>
#include <optional>
#include <span>

namespace khaoz::render::gltf {

struct glb {
    byte_view json;
    std::optional<byte_view> binary;
};

[[nodiscard]] bool has_glb_magic(std::span<const std::byte> file);

// The JSON chunk and the binary chunk of a GLB. The views borrow the file.
[[nodiscard]] glb read_glb(std::span<const std::byte> file);

} // namespace khaoz::render::gltf
