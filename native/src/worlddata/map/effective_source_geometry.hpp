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

/// Finds the place of records that are read one by one.
struct record_places {
    effective_source_geometry::surface_lookup surface;
    /// None for a record that is not here.
    effective_source_geometry::record_lookup stored;
    /// The pose of a record of its own.
    std::function<std::optional<space_pose>(std::string_view)> pose;
    std::function<bool(patch_key_view)> read;
};

/// True for a wall or a link without one of the records that it stands on, although their patch has been read.
[[nodiscard]] bool lacks_a_part(const topology_record& record, const record_places& places);

/// The box around a record, and for a wall around its lines. A line in a patch that nobody has read does not count yet.
/// None when that covers no ground, for a wall that lacks a line, and for a link.
[[nodiscard]] std::optional<membership_rect> record_extent(const fp::FpScope& scope, const topology_record& record,
                                                           const record_places& places);

/// True when the test holds for the box around a record. A link lies where any record does that carries it, and nowhere
/// when it lacks one.
template <typename Test>
bool record_lies_over(const fp::FpScope& scope, const topology_record& record, const record_places& places,
                      const Test& test) {
    if (!std::holds_alternative<vertical_link>(record.value)) {
        const auto extent = record_extent(scope, record, places);
        return extent && test(*extent);
    }
    bool found = false;
    if (!lacks_a_part(record, places))
        visit_carriers(record, [&](const record_ref& reference) {
            const auto* carrier = found ? nullptr : places.stored(reference);
            // A link is no carrier.
            found = found || (carrier && !std::holds_alternative<vertical_link>(carrier->value) &&
                              record_lies_over(scope, *carrier, places, test));
        });
    return found;
}

/// Visits the patches that nobody has read and that can tell the place of a wall or a link.
template <typename Visit>
void visit_elsewhere(const topology_record& record, const record_places& places, const Visit& visit) {
    if (lacks_a_part(record, places))
        return;
    visit_carriers(record, [&](const record_ref& carrier) {
        if (!places.read(carrier.anchor))
            visit(carrier.anchor);
        else if (const auto* wall = places.stored(carrier); wall && std::holds_alternative<wall_strip>(wall->value))
            visit_elsewhere(*wall, places, visit);
    });
}

} // namespace khaoz::worlddata::map
