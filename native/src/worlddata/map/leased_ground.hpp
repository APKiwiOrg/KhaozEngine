#pragma once

#include "stored_ground.hpp"

#include <vector>

namespace khaoz::worlddata::map {

/// The ground of a generation of format 9.
class leased_ground final : public stored_ground {
  public:
    explicit leased_ground(std::shared_ptr<const map_lease> lease) noexcept : lease_(std::move(lease)) {}

    [[nodiscard]] std::string_view snapshot_id() const noexcept override { return lease_->picture().snapshot_id; }
    [[nodiscard]] std::string_view root_sha256() const noexcept override;
    [[nodiscard]] std::string_view folder() const noexcept override { return lease_->picture().folder; }
    [[nodiscard]] const map_surface* surface(std::string_view id) const override { return lease_->surface(id); }
    [[nodiscard]] lattice_result<std::vector<record_ref>> over(const membership_rect&) const noexcept override {
        return std::vector<record_ref>{};
    }
    [[nodiscard]] ground_session open(const space_scope& scope, const ground_options& options) const noexcept override;
    [[nodiscard]] std::vector<const map_surface*> every_floor() const;

  private:
    std::shared_ptr<const map_lease> lease_;
};

} // namespace khaoz::worlddata::map
