#pragma once

#include "manifest.hpp"

namespace khaoz::worlddata::tiles {

[[nodiscard]] bool same_manifest_identity(const manifest& a, const manifest& b);
[[nodiscard]] std::string encode_manifest_rows(const manifest& value);
[[nodiscard]] bool decode_manifest_rows(std::string_view bytes, manifest& value);

} // namespace khaoz::worlddata::tiles
