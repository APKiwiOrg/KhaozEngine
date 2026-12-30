#pragma once

#include "plant_paint.hpp"
#include "scene_acquisition_admission.hpp"

#include <map>
#include <memory>
#include <mutex>

namespace khaoz::worlddata::map {

/// The admitted world-paint sources of one floor preparation.
class plant_world_paint {
  public:
    plant_world_paint(scene_acquisition_admission* admission, bool keep_sources, std::size_t* compiles);

    ~plant_world_paint();

    [[nodiscard]] plant_status apply(const ground_shape_view& target, const effective_surface& surface,
                                     const surface_patch& patch, std::span<paint_coverage> paint);

  private:
    struct source {
        const effective_surface* surface;
        std::unique_ptr<ground_shape> geometry;
    };

    [[nodiscard]] std::optional<std::size_t> kept_faces(const effective_surface& surface, const surface_patch& patch);
    [[nodiscard]] std::optional<plant_status> apply_kept(const ground_shape_view& target,
                                                         const effective_surface& surface, const surface_patch& patch,
                                                         std::span<paint_coverage> paint);
    void forget() noexcept;

    scene_acquisition_admission* admission_;
    std::size_t* compiles_;
    std::mutex mutex_;
    using source_index = std::map<const surface_patch*, source>;
    std::optional<source_index> sources_;
    bool discarded_ = false;
    std::optional<scene_acquisition_admission::optional_workspace> storage_;
};

} // namespace khaoz::worlddata::map
