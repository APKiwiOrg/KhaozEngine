#pragma once

#include "effective_source_input.hpp"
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
    [[nodiscard]] virtual std::span<const space_storey> storeys() const noexcept { return {}; }
    [[nodiscard]] virtual std::optional<space_pose> record_pose(std::string_view) const noexcept { return {}; }
    /// The records of a patch that count, or nothing when all of them do.
    [[nodiscard]] virtual const held_record_ids* held(patch_key_view) const noexcept { return nullptr; }
    /// False for a patch that a scene has not read, or has read for some of its records alone.
    [[nodiscard]] virtual bool holds_whole(patch_key_view) const noexcept { return true; }
    /// False for a record that a scene has not read.
    [[nodiscard]] virtual bool holds(const record_ref&) const noexcept { return true; }
    /// Whether a record of a patch beside the window lies over it, or nothing when its shape decides.
    [[nodiscard]] virtual std::optional<bool> lies_over(const record_ref&) const noexcept { return std::nullopt; }
};

} // namespace khaoz::worlddata::map
