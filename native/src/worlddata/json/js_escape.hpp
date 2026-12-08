#pragma once

#include <string>
#include <string_view>

namespace khaoz::worlddata::json {

void append_escaped(std::string&, std::string_view utf8);

} // namespace khaoz::worlddata::json
