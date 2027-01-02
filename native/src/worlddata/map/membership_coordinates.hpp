#pragma once

#include "space_effective_view.hpp"

#include <optional>
#include <variant>

namespace khaoz::worlddata::map {

struct membership_rect {
    exact_xz minimum;
    exact_xz maximum;

    [[nodiscard]] bool contains(exact_xz point) const noexcept;
    [[nodiscard]] bool covers(const membership_rect& other) const noexcept;
    [[nodiscard]] bool touches(const membership_rect& other) const noexcept;
};

struct membership_scope {
    membership_rect horizontal;
    std::optional<exact_value> low;
    std::optional<exact_value> high;

    [[nodiscard]] bool contains(exact_point point) const noexcept;
};

[[nodiscard]] bool finite(membership_frame_point point) noexcept;
[[nodiscard]] exact_status observer_world(membership_frame_point point, exact_point& world) noexcept;
/// MapSurfaceScope.WorldRectangle.
[[nodiscard]] exact_status scope_rectangle(const space_scope& scope, membership_rect& result) noexcept;
[[nodiscard]] exact_status exact_scope(const space_scope& scope, membership_scope& result) noexcept;

using scope_admission = std::variant<bool, exact_status>;
/// Converts bounds one at a time as C# does, so a bound behind the first one left is never refused.
[[nodiscard]] scope_admission exact_admission(const space_scope& scope, exact_point point) noexcept;
[[nodiscard]] exact_status membership_world(const ground_frame& frame, lattice_address address,
                                            exact_xz& point) noexcept;

} // namespace khaoz::worlddata::map
