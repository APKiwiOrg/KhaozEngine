#pragma once

#include "plant_chunk_view.hpp"
#include "space_geometry.hpp"

#include <optional>
#include <span>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

class plant_read_reach {
  public:
    [[nodiscard]] bool include(const fp::FpScope& scope, const effective_surface& surface) noexcept;
    [[nodiscard]] double distance(float fade) const noexcept { return fade > 0 ? neighbour_ + centre_ : centre_; }

  private:
    double centre_ = 0;
    double neighbour_ = 0;
};

struct plant_tile_location {
    std::int64_t column;
    std::int64_t row;
    float tx;
    float tz;
};

class plant_grid_coordinates {
  public:
    plant_grid_coordinates() = default;
    plant_grid_coordinates(const fp::FpScope& scope, const effective_surface& surface, float unit) noexcept;

    [[nodiscard]] plant_tile_location locate(float_xz world) const noexcept;
    [[nodiscard]] std::variant<float_xz, plant_status> centre(const fp::FpScope& scope, lattice_cell cell) const;
    [[nodiscard]] const resource_pose* pose() const noexcept { return pose_ptr(pose_); }
    [[nodiscard]] float world_cell_size() const noexcept;

  private:
    ground_frame frame_{};
    float unit_ = 1.0F;
    std::optional<resource_pose> pose_;
    double sine_ = 0;
    double cosine_ = 1;
};

class plant_pose_bounds {
  public:
    plant_pose_bounds(const fp::FpScope& scope, const ground_frame& frame, const resource_pose* pose) noexcept
        : scope_(scope), frame_(frame), pose_(pose) {}

    [[nodiscard]] std::optional<membership_rect> certified(lattice_rect cells) const noexcept;
    [[nodiscard]] std::optional<membership_rect> slots(patch_key_view key,
                                                       std::span<const std::int32_t> cells) const noexcept;
    [[nodiscard]] std::optional<membership_rect> physical(const ground_shape_view& shape) const noexcept;
    [[nodiscard]] std::optional<membership_rect> room(const water_domain& domain) const noexcept;

  private:
    [[nodiscard]] std::optional<membership_rect> corners(lattice_rect cells) const noexcept;

    const fp::FpScope& scope_;
    const ground_frame& frame_;
    const resource_pose* pose_;
};

class plant_bounds_index {
  public:
    void build(std::vector<membership_rect> boxes);
    [[nodiscard]] bool touches(membership_rect area) const noexcept;

  private:
    struct node {
        membership_rect bounds;
        std::size_t right;
    };

    void add(std::span<membership_rect> boxes);
    [[nodiscard]] bool touches(std::size_t at, const membership_rect& area) const noexcept;

    std::vector<node> nodes_;
};

} // namespace khaoz::worlddata::map
