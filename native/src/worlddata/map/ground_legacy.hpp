#pragma once

#include "ground_surface.hpp"

#include "common/fp_scope.hpp"

namespace khaoz::worlddata::map {

/// MapLegacyBilinear.Evaluate, with the float operations of the old tile ground.
[[nodiscard]] float legacy_bilinear(const fp::FpScope& scope, cell_corners centimetres, float fx, float fz) noexcept;

enum class legacy_status : std::uint8_t { ok, surface_mismatch, cell_outside_patch, height_out_of_range, overflow };

struct legacy_height {
    legacy_status status;
    float metres;
};

/// MapLegacyBilinear.HeightMetres.
[[nodiscard]] legacy_height legacy_height_metres(const ground_surface& surface, const surface_patch& patch,
                                                 exact_xz world) noexcept;

struct float_xz {
    float x;
    float z;
};

struct lattice_location {
    std::int64_t x;
    std::int64_t z;
    float local_x;
    float local_z;
};

struct cell_fraction {
    float x;
    float z;
};

/// MapFoliageSupportGrid.Locate and LocalIn for a surface without a transform.
class support_grid {
  public:
    /// Takes a frame that check_frame accepted.
    explicit support_grid(const ground_frame& frame) noexcept;
    [[nodiscard]] lattice_location locate(const fp::FpScope& scope, float_xz world) const noexcept;
    [[nodiscard]] cell_fraction local_in(const fp::FpScope& scope, float_xz world, lattice_cell cell) const noexcept;

  private:
    [[nodiscard]] cell_fraction tile(float_xz world) const noexcept;

    float cell_;
    bool flipped_;
};

} // namespace khaoz::worlddata::map
