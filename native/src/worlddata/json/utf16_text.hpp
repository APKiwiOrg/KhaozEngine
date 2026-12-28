#pragma once

#include <string>
#include <string_view>

namespace khaoz::worlddata::json {

[[nodiscard]] bool pairs_up(std::u16string_view units) noexcept;

/// Half a pair on its own becomes U+FFFD, as in Encoding.UTF8 and System.Text.Json.
void append_utf8(std::string& text, std::u16string_view units);

} // namespace khaoz::worlddata::json
