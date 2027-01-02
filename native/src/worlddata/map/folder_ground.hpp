#pragma once

#include "folder_scene_loads.hpp"
#include "stored_ground.hpp"

#include <memory>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {

/// The ground of a map folder. It finds and reads the same patches as a generation of format 9.
class folder_ground final : public stored_ground {
  public:
    explicit folder_ground(std::shared_ptr<folder_scene_loads> loads) noexcept : loads_(std::move(loads)) {}

    [[nodiscard]] std::string_view snapshot_id() const noexcept override { return loads_->world_digest(); }
    [[nodiscard]] std::string_view root_sha256() const noexcept override { return loads_->world_digest(); }
    /// What a window has read never changes, so nobody has to look at a file again.
    [[nodiscard]] std::string_view folder() const noexcept override { return {}; }
    [[nodiscard]] const map_surface* surface(std::string_view id) const override;
    [[nodiscard]] lattice_result<std::vector<record_ref>> over(const membership_rect& window) const noexcept override;
    [[nodiscard]] ground_session open(const space_scope& scope, const ground_options& options) const noexcept override;

  private:
    std::shared_ptr<folder_scene_loads> loads_;
};

} // namespace khaoz::worlddata::map
