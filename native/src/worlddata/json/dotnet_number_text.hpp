#pragma once

#include <string>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::json {

void append_number(const fp::FpScope&, std::string&, float);
void append_number(const fp::FpScope&, std::string&, double);

} // namespace khaoz::worlddata::json
