#pragma once

#include "manifest_write.hpp"

namespace khaoz::worlddata::tiles {

[[nodiscard]] bool matches_manifest_read_back(const version& snapshot, const save_rows& rows, const manifest& saved);
[[nodiscard]] std::string encode_manifest_metadata(const manifest& value);

} // namespace khaoz::worlddata::tiles
