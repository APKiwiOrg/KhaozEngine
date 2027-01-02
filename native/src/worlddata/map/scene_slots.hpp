#pragma once

#include "posed_surface.hpp"
#include "scene_native.hpp"
#include "space_effective_view.hpp"

#include <cstddef>
#include <functional>
#include <optional>
#include <span>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// The patches that the views of a scene ask for by their slots, where something is moved or a footprint of a building
/// ends at ground of the map. Their ground may lie beside each window, so no search finds them.
class scene_slots {
  public:
    scene_slots(const scene_native_ground& scene, const stored_ground& ground);

    void known(std::string_view surface) { floors_.push_back(surface); }
    void known(const surface_patch_view& patch) { patches_.push_back(&patch); }

    /// The next patch that a view asks for and that the scene has never read, or none when nothing that the scene knows
    /// leads to another one.
    [[nodiscard]] std::optional<patch_key_view> next(const std::function<bool(patch_key_view)>& read);

  private:
    void bounds(const fp::FpScope& scope, const space_footprint& footprint);
    void bounds(const fp::FpScope& scope, const scene_built_footprint& footprint);
    void bounds(const fp::FpScope& scope, const effective_surface& lattice, patch_key_view slot,
                std::span<const std::int32_t> cells, std::span<const effective_surface> asked);
    void ask(const fp::FpScope& scope, const effective_surface& surface, std::span<const membership_rect> places);

    const scene_native_ground* scene_;
    const stored_ground* ground_;
    std::vector<std::string_view> floors_;
    std::vector<const scene_built_footprint*> built_;
    std::vector<const surface_patch_view*> patches_;
    std::vector<patch_key_view> asked_;
    std::size_t next_floor_ = 0;
    std::size_t next_built_ = 0;
    std::size_t next_patch_ = 0;
    std::size_t next_asked_ = 0;
};

} // namespace khaoz::worlddata::map
