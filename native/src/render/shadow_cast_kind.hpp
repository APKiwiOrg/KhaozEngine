#pragma once

#include "khaoz/khaoz_render.h"

#include <cstddef>
#include <cstdint>

namespace khaoz::render {

enum class shadow_cast_kind : uint8_t { none, opaque, dissolving, dissolving_inverted };

// The kinds that cast, each with a program of its own.
inline constexpr std::size_t caster_kinds = 3;

constexpr std::size_t caster_index(shadow_cast_kind kind) noexcept {
    return static_cast<std::size_t>(kind) - static_cast<std::size_t>(shadow_cast_kind::opaque);
}

template <typename Row> bool dissolves(const Row& source) noexcept {
    return source.dissolve > 0.0F || source.dissolve_complement > 0.0F;
}

template <typename Row> shadow_cast_kind cast_kind(const Row& source) noexcept {
    if ((source.flags & KHAOZ_RENDER_RIGID_CASTS_SHADOWS) == 0)
        return shadow_cast_kind::none;
    if (!dissolves(source) && (source.flags & KHAOZ_RENDER_RIGID_CUT_INSIDE_INTERIORS) == 0)
        return shadow_cast_kind::opaque;
    return (source.flags & KHAOZ_RENDER_RIGID_INVERT_SHADOW_DISSOLVE) != 0 ? shadow_cast_kind::dissolving_inverted
                                                                           : shadow_cast_kind::dissolving;
}

} // namespace khaoz::render
