#pragma once

#include "khaoz/khaoz_render.h"

#include <cmath>
#include <cstdint>

namespace khaoz::render {

enum class shadow_cast_kind : uint8_t { none, opaque, dissolving, dissolving_inverted };

inline bool dissolves(const khaoz_render_rigid_instance& source) noexcept {
    return source.dissolve > 0.0F || source.dissolve_complement > 0.0F;
}

inline shadow_cast_kind cast_kind(const khaoz_render_rigid_instance& source) noexcept {
    if ((source.flags & KHAOZ_RENDER_RIGID_CASTS_SHADOWS) == 0)
        return shadow_cast_kind::none;
    if (!dissolves(source) && (source.flags & KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS) == 0)
        return shadow_cast_kind::opaque;
    return (source.flags & KHAOZ_RENDER_RIGID_INVERT_SHADOW_DISSOLVE) != 0 ? shadow_cast_kind::dissolving_inverted
                                                                           : shadow_cast_kind::dissolving;
}

// Managed compares thresholds with float.Equals, which holds for two NaN values.
inline bool same_threshold(float left, float right) noexcept {
    return left == right || (std::isnan(left) && std::isnan(right));
}

} // namespace khaoz::render
