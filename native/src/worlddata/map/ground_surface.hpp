#pragma once

#include "ground_lattice.hpp"
#include "ground_topology.hpp"
#include "surface_patch.hpp"

namespace khaoz::worlddata::map {

enum class surface_role : std::uint8_t { support_floor, ceiling, paint_override };
enum class presence_policy : std::uint8_t { native, legacy_tile_world };

inline constexpr std::uint8_t cell_no_draw = 8;
inline constexpr std::uint8_t cell_feather_overlay = 16;

/// The members of MapSurfaceRef that shape the ground. Role and policy keep their bytes, so a bad one is refused.
struct ground_surface {
    std::string_view id;
    ground_frame frame;
    std::uint8_t role = 0;
    std::uint8_t policy = 0;
    std::int32_t paint_priority = 0;
};

[[nodiscard]] inline bool legacy_ground_fallback(const ground_surface& surface, const surface_cell& cell) noexcept {
    return surface.policy == static_cast<std::uint8_t>(presence_policy::legacy_tile_world) &&
           (cell.underlay == 0 || (cell.flags & cell_no_draw) != 0);
}

/// MapValidatedSurfacePatch. The patch and the surface id stay the caller's and outlive this value.
class validated_ground {
  public:
    [[nodiscard]] const ground_surface& surface() const noexcept { return surface_; }
    [[nodiscard]] const surface_patch_view& patch() const noexcept { return *patch_; }
    [[nodiscard]] surface_role role() const noexcept { return static_cast<surface_role>(surface_.role); }
    [[nodiscard]] bool legacy() const noexcept {
        return surface_.policy == static_cast<std::uint8_t>(presence_policy::legacy_tile_world);
    }
    /// A legacy tile cell that physical ground leaves to the old recipe.
    [[nodiscard]] bool fallback(const surface_cell& cell) const noexcept {
        return legacy_ground_fallback(surface_, cell);
    }

    /// Checks cells in order until a refusal or the patch face limit, returning the physical count reached.
    [[nodiscard]] static std::variant<validated_ground, refusal>
    for_membership(const ground_surface& surface, const surface_patch& patch, std::int64_t& faces) noexcept;
    /// The same value again, for a caller whose earlier check of this patch passed.
    [[nodiscard]] static validated_ground checked_before(const ground_surface& surface,
                                                         const surface_patch& patch) noexcept {
        return {surface, patch.data()};
    }

  private:
    static std::optional<refusal> check_surface(const ground_surface& surface, patch_key_view key) noexcept;
    static std::optional<refusal> check_cell(const ground_surface& surface, const surface_patch_view& patch,
                                             std::size_t index) noexcept;
    friend std::variant<validated_ground, refusal> validate_ground(const ground_surface&,
                                                                   const surface_patch&) noexcept;
    validated_ground(const ground_surface& surface, const surface_patch_view& patch) noexcept
        : surface_(surface), patch_(&patch) {}

    ground_surface surface_;
    const surface_patch_view* patch_;
};

/// MapSurfaceCompiler.Validate. The patch passed its local rules when it was decoded.
[[nodiscard]] std::variant<validated_ground, refusal> validate_ground(const ground_surface& surface,
                                                                      const surface_patch& patch) noexcept;

[[nodiscard]] inline std::int32_t corner_height(const surface_patch_view& patch, std::int32_t x,
                                                std::int32_t z) noexcept {
    return patch.heights[static_cast<std::size_t>(z) * static_cast<std::size_t>(patch.rectangle.width + 1) +
                         static_cast<std::size_t>(x)];
}

[[nodiscard]] inline cell_corners heights_of(const surface_patch_view& patch, std::int32_t x, std::int32_t z) noexcept {
    return {corner_height(patch, x, z), corner_height(patch, x + 1, z), corner_height(patch, x, z + 1),
            corner_height(patch, x + 1, z + 1)};
}

} // namespace khaoz::worlddata::map
