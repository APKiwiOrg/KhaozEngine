#pragma once

#include "frame_targets.hpp"
#include "gfx/recorder.hpp"
#include "recorded_frame_diagnostics.hpp"

namespace khaoz::render {

inline constexpr gfx::pixel_format outline_coverage_format = gfx::pixel_format::r8_unorm;
inline constexpr gfx::pixel_format outline_visible_format = gfx::pixel_format::rg16_float;
inline constexpr gfx::pixel_format outline_depth_format = gfx::pixel_format::r32_float;

// What the masks draw into, and the single-sample image the composite reads.
struct outline_mask_image {
    gfx::texture_handle raster;
    gfx::texture_handle sampled;
    gfx::texture_desc description{0, 0, outline_coverage_format, gfx::texture_usage::render_target};

    // Resolves what was drawn and makes its smaller levels, each only where the image has them.
    void finish(const gfx::recorder& commands) const;
    // The base level of the image, for a reader of the record.
    [[nodiscard]] recorded_lut recorded() const noexcept {
        return {sampled,
                {description.width, description.height, description.format, gfx::texture_usage::render_target}};
    }
};

// The images every group draws into in turn, at the size and sample count of the scene targets that own them.
struct outline_masks {
    outline_mask_image coverage;
    outline_mask_image visible;
    outline_mask_image visible_depth;
    gfx::framebuffer_handle full;
    gfx::framebuffer_handle visible_only;

    [[nodiscard]] static outline_masks ensure(frame_targets& targets);
};

} // namespace khaoz::render
