#pragma once

#include <string>
#include <string_view>

namespace khaoz::worlddata {

/// The name as .NET's ordinal comparison without case sees it. Takes text without escapes and in valid UTF-8.
[[nodiscard]] std::string folded_member_name(std::string_view key);

} // namespace khaoz::worlddata
