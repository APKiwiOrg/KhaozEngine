#pragma once

#include <string>
#include <string_view>

namespace khaoz::worlddata::json {

void append_escaped(std::string&, std::string_view utf8);

/// The raw text of a string or name token without its escapes. The reader's fault() must not be `surrogate`.
[[nodiscard]] std::string unescaped(std::string_view raw);

} // namespace khaoz::worlddata::json
