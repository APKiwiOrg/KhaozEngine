#pragma once

#include <string>
#include <string_view>

namespace khaoz::worlddata::map {

/// The text that .NET reads from a file: the byte order mark decides the encoding, and every
/// ill-formed part becomes U+FFFD.
[[nodiscard]] std::string decoded_file(std::string_view bytes);

} // namespace khaoz::worlddata::map
