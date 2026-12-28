#pragma once

#include <cstddef>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

/// Compares two names as C#'s OrdinalIgnoreCase does.
[[nodiscard]] bool same_member_name(std::string_view left, std::string_view right);

/// An order in which names that differ only in case stand together.
[[nodiscard]] bool member_name_before(std::string_view left, std::string_view right);

/// Counts the input bytes consumed by the member comparator.
[[nodiscard]] std::size_t member_name_bytes_compared_for_tests(std::string_view left, std::string_view right);

/// Adds a member to a field path as MapDocumentJsonPath does.
void append_property(std::string& path, std::string_view name);

} // namespace khaoz::worlddata::map
