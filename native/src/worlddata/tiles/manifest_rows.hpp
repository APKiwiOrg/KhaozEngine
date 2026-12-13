#pragma once

#include "manifest.hpp"

namespace khaoz::worlddata::tiles {

[[nodiscard]] std::string encode_manifest_rows(const manifest& value);
[[nodiscard]] bool decode_manifest_rows(std::string_view bytes, manifest& value);

} // namespace khaoz::worlddata::tiles
