#pragma once

#include "scoped_acquisition.hpp"

#include <memory>
#include <span>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

struct paint_window_search;

struct ground_options {
    /// The floors to search, each of them out of this ground and in the order of their names. None for a session that
    /// only reads patches by their keys.
    std::span<const map_surface* const> floors{};
    /// Whether each floor that is left out counts as one checked row.
    bool charge_skipped = false;
    std::shared_ptr<surface_page_budget> shared_budget{};
    scene_acquisition_admission* scene_admission = nullptr;
    surface_payload_observer payloads{};
    /// Whether this is a search around one patch and no window. Then nobody asks which records lie over its scope.
    bool around_patch = false;
    /// Where the window and the floors stand in the world. It outlives the session. Null when the scope is in metres of
    /// the world and no floor is moved.
    const paint_window_search* paint = nullptr;
};

using ground_session = std::variant<std::unique_ptr<acquisition_source>, refusal>;

/// The ground as a map stores it, before anything is placed on it. Every answer points into it.
class stored_ground {
  public:
    stored_ground() = default;
    stored_ground(const stored_ground&) = delete;
    stored_ground& operator=(const stored_ground&) = delete;
    virtual ~stored_ground() = default;

    [[nodiscard]] virtual std::string_view snapshot_id() const noexcept = 0;
    /// Empty when the map has no digest of its own ground.
    [[nodiscard]] virtual std::string_view root_sha256() const noexcept = 0;
    /// The folder whose files hold patches, empty when nothing outside can change them.
    [[nodiscard]] virtual std::string_view folder() const noexcept = 0;
    /// Null for a floor that the map does not have.
    [[nodiscard]] virtual const map_surface* surface(std::string_view id) const = 0;
    /// The records that lie over a window in metres of the world, whatever ground is under them, in the order of their
    /// patches and names. None from a ground that finds records only by the patches that they touch.
    [[nodiscard]] virtual lattice_result<std::vector<record_ref>>
    over(const membership_rect& window) const noexcept = 0;
    /// The session keeps what it needs of this ground alive.
    [[nodiscard]] virtual ground_session open(const space_scope& scope,
                                              const ground_options& options) const noexcept = 0;
};

/// The floors of a map that a product lies on.
struct native_ground {
    std::shared_ptr<const stored_ground> ground;
    std::span<const map_surface* const> floors{};
    /// Whether these are all floors of the map.
    bool whole = false;
};

} // namespace khaoz::worlddata::map
