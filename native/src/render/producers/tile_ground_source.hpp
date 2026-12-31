#pragma once

#include "common/fp_scope.hpp"
#include "khaoz/worlddata/tiles_read.hpp"
#include "tile_ground_vertex.hpp"

#include <cstddef>
#include <cstdint>
#include <exception>
#include <optional>
#include <span>
#include <unordered_map>
#include <vector>

namespace khaoz::render::producers {

inline constexpr std::int32_t tile_region_edge = 64;

struct material_slot {
    std::uint16_t material;
    std::int32_t slot;
};

struct tile_ground_settings {
    bool coarse;
    bool smooth_normals;
    float jitter_amplitude;
    float feather_width_metres;
    /// Sorted by material, without a repeat.
    std::span<const material_slot> slots;
};

/// Thrown when the mesh needs a material that the slot table leaves out.
struct missing_slot : std::exception {
    explicit missing_slot(std::uint16_t value) noexcept : material(value) {}
    std::uint16_t material;
};

/// The channels of one region and plane, read by tile and corner coordinates local to the region.
class tile_ground_source {
  public:
    tile_ground_source(const fp::FpScope& scope, const worlddata::tiles::ground_channel& ground,
                       const worlddata::tiles::height_channel& height,
                       const worlddata::tiles::materials_channel& materials, const tile_ground_settings& settings,
                       std::int32_t plane);

    [[nodiscard]] const tile_ground_settings& settings() const noexcept { return settings_; }
    [[nodiscard]] float tile_size() const noexcept { return ground_.origin.metres_per_tile; }

    /// Tiles from -2 to 65.
    [[nodiscard]] const worlddata::tiles::cell_desc& cell(std::int32_t x, std::int32_t z) const noexcept;
    [[nodiscard]] std::span<const worlddata::tiles::ground_triangle>
    triangles(const worlddata::tiles::cell_desc& cell) const noexcept {
        return ground_.triangles.subspan(cell.triangle_offset, cell.triangle_count);
    }

    /// Corners from 0 to 64.
    [[nodiscard]] std::int16_t height_cm(std::int32_t x, std::int32_t z) const noexcept;
    [[nodiscard]] ground_point point(std::int32_t x, std::int32_t z, const corner_slots& slots,
                                     std::array<float, 4> weights) const noexcept;
    [[nodiscard]] std::int32_t corner_slot(std::int32_t x, std::int32_t z);

    [[nodiscard]] std::int32_t slot_of(std::uint16_t material) const;
    [[nodiscard]] bool is_water(std::uint16_t material) const noexcept;
    /// The material's own feather width, else the setting, capped to half a tile.
    [[nodiscard]] float feather_width(std::uint16_t material) const noexcept;

  private:
    struct corner {
        xyz position;
        xyz normal;
        float jitter;
        std::uint16_t material;
        std::optional<std::int32_t> slot;
    };

    [[nodiscard]] float metres(std::int32_t x, std::int32_t z) const noexcept;
    [[nodiscard]] std::uint16_t visible_underlay(std::int32_t x, std::int32_t z) const noexcept;
    [[nodiscard]] corner read_corner(std::int32_t x, std::int32_t z) const noexcept;
    [[nodiscard]] float jitter_of(std::int32_t x, std::int32_t z) const noexcept;

    const worlddata::tiles::ground_channel& ground_;
    const worlddata::tiles::height_channel& height_;
    const tile_ground_settings& settings_;
    std::int32_t plane_;
    std::unordered_map<std::uint16_t, const worlddata::tiles::material_row*> materials_;
    std::vector<corner> corners_;
};

} // namespace khaoz::render::producers
