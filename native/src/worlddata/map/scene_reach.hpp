#pragma once

#include "effective_source_geometry.hpp"
#include "scene_native.hpp"
#include "stored_records.hpp"

#include <cstdint>
#include <map>
#include <optional>
#include <set>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

[[nodiscard]] std::optional<space_pose> scene_pose(const scene_native_ground& scene, std::string_view kind,
                                                   std::string_view id);
/// A surface of the map as it stands in the scene.
[[nodiscard]] effective_surface scene_surface(const scene_native_ground& scene, const stored_ground& ground,
                                              std::string_view id);

/// Tells which of the patches that a scene has read for some of their records count for a window as a whole.
class scene_reach {
  public:
    /// The patches are those that the scene has read. Their number grows while it reads.
    scene_reach(const scene_native_ground& scene, const stored_ground& ground, stored_records::patch_lookup patches,
                scene_acquisition_admission::workspace* workspace);
    ~scene_reach();
    scene_reach(const scene_reach&) = delete;
    scene_reach& operator=(const scene_reach&) = delete;

    [[nodiscard]] bool counts(const surface_patch_view& patch);

    /// The next patch near a window that a wall or a link of a read patch stands in and that was not here.
    [[nodiscard]] std::optional<patch_key_view> next_near();

  private:
    struct far_patch {
        const map_surface* surface;
        std::int64_t slot_x;
        std::int64_t slot_z;
    };
    struct open_record {
        const topology_record* record;
        std::vector<far_patch> elsewhere;
    };

    void reserve(std::uint64_t bytes);
    [[nodiscard]] const effective_surface& surface(std::string_view id);
    [[nodiscard]] bool touches(const membership_rect& extent) const;

    const scene_native_ground* scene_;
    const stored_ground* ground_;
    scene_acquisition_admission::workspace* workspace_;
    std::uint64_t reserved_ = 0;
    stored_records::patch_lookup patches_;
    stored_records stored_;
    effective_surface stands_;
    record_places places_;
    // The walls and links of a patch that did not count, with the patches that they stand in and that were not here.
    std::map<patch_key_view, std::vector<open_record>, surface_detail::key_less> open_;
    std::set<patch_key_view, surface_detail::key_less> near_;
};

} // namespace khaoz::worlddata::map
