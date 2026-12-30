#pragma once

#include "space_effective_view.hpp"

#include <string>
#include <variant>

namespace khaoz::worlddata::map {

/// The first rule of MapSurfaceScopeAdmission that the scope breaks.
[[nodiscard]] std::optional<refusal> check_scope(const space_scope& scope) noexcept;
/// MapSurfaceScope.Digest of a scope that check_scope accepts.
[[nodiscard]] std::variant<std::string, refusal> scope_digest(const space_scope& scope) noexcept;

} // namespace khaoz::worlddata::map
