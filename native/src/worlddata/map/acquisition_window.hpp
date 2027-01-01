#pragma once

#include "native_bound_slots.hpp"
#include "scoped_acquisition.hpp"

namespace khaoz::worlddata::map {

/// Discovery and record expansion are shared. Each mode supplies the final bound and pose rules.
class acquisition_window {
  public:
    virtual ~acquisition_window() = default;
    virtual void validate_identity(acquisition_identity) const {}
    [[nodiscard]] virtual std::vector<patch_key_view> bounds(const space_scope& scope, const acquisition_facts& facts,
                                                             const acquisition_keys& reserved,
                                                             const bound_surface_lookup& surface) const = 0;
    virtual void publish(map_effective_view&) const noexcept {}
    /// True when surfaces and records can stand somewhere else than on their lattice.
    [[nodiscard]] virtual bool places_buildings() const noexcept { return false; }
    [[nodiscard]] virtual std::span<const space_storey> storeys() const noexcept { return {}; }
    [[nodiscard]] virtual std::optional<space_pose> record_pose(std::string_view) const noexcept { return {}; }
};

} // namespace khaoz::worlddata::map
