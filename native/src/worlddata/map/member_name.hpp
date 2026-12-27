#pragma once

#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

/// Compares two names as C#'s OrdinalIgnoreCase does. Only ASCII letters fold until folded_member_name is here.
[[nodiscard]] bool same_member_name(std::string_view left, std::string_view right) noexcept;

/// The form of a name in which two names that differ only in case are equal.
[[nodiscard]] std::string member_key(std::string_view name);

/// Adds a member to a field path as MapDocumentJsonPath does.
void append_property(std::string& path, std::string_view name);

} // namespace khaoz::worlddata::map
