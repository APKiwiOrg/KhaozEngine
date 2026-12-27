#pragma once

#include <string>
#include <string_view>

namespace khaoz::worlddata {

/// One spelling for names that .NET calls equal without case, ASCII letters small. Takes valid UTF-8 without escapes.
[[nodiscard]] std::string folded_member_name(std::string_view key);

} // namespace khaoz::worlddata
