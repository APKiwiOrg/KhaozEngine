#pragma once

#include "effective_source_input.hpp"
#include "membership_coordinates.hpp"
#include "posed_surface.hpp"

#include "resource_pose.hpp"

#include <functional>

namespace khaoz::worlddata::map {

[[nodiscard]] inline resource_pose pose_of(space_pose pose) noexcept {
    return resource_pose({pose.x, pose.y, pose.z, pose.yaw_radians, pose.scale});
}

[[nodiscard]] std::optional<space_pose> effective_record_transform(std::span<const effective_record_pose> poses,
                                                                   std::string_view id) noexcept;

struct effective_record_extent {
    record_ref reference;
    membership_rect bounds;
};

/// The ground under a patch whose surface stands under this pose.
[[nodiscard]] membership_rect patch_extent(const fp::FpScope& scope, const ground_frame& frame,
                                           std::optional<space_pose> pose, const surface_patch_view& patch);

/// The ground under the ring of a room that stands under this pose.
[[nodiscard]] std::optional<membership_rect> ring_extent(const fp::FpScope& scope, const topology_record& ring,
                                                         std::optional<space_pose> pose);

/// Computes managed discovery bounds using existing turned-cell and vertex geometry.
class effective_source_geometry {
  public:
    using surface_lookup = std::function<const effective_surface&(std::string_view)>;
    /// None for a record that is not here.
    using record_lookup = std::function<const topology_record*(const record_ref&)>;

    effective_source_geometry(const fp::FpScope& scope, const surface_lookup& surface, const record_lookup& records,
                              std::span<const effective_record_pose> poses) noexcept
        : scope_(scope), surface_(surface), records_(records), poses_(poses) {}

    [[nodiscard]] membership_rect patch(const surface_patch_view& patch) const;
    /// The box around a record. A wall lies between its chains, and a link lies where the records that carry it lie.
    /// None when one of them is not here. Then only a window over the patch of the record says what is missing.
    [[nodiscard]] std::optional<membership_rect> record(const topology_record& row) const;

  private:
    [[nodiscard]] exact_xz vertex(lattice_vertex value) const;
    [[nodiscard]] cell_polygon cell(patch_key_view key, std::int32_t index) const;
    [[nodiscard]] membership_rect prism(const prism_domain& value, std::string_view id) const;

    const fp::FpScope& scope_;
    const surface_lookup& surface_;
    const record_lookup& records_;
    std::span<const effective_record_pose> poses_;
};

} // namespace khaoz::worlddata::map
