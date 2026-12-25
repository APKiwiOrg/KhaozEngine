#pragma once

#include "frame_math.hpp"
#include "interior_field_lookup.hpp"

#include <span>

namespace khaoz::render {

// The interior field of a frame and the lanes its shaders read it through. A key without a live field or a window that
// is not finite leaves both out.
struct interior_cut_image {
    khaoz_render_resource_token field{};
    frame_vec4 window{};
    frame_vec4 heights{};

    void pack(const khaoz_render_interior_cut& cut, interior_field_lookup fields) noexcept;
    void write(std::span<float, 8> lanes) const noexcept;
};

} // namespace khaoz::render
