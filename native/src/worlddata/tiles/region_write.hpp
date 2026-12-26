#pragma once

#include "file_write.hpp"

namespace khaoz::worlddata::tiles {

/// The bytes of the file of one resident region: one line, trimmed and in the order of a save.
/// Refuses what no load would accept again. It throws write_refused.
[[nodiscard]] std::string write_region_file(const version& snapshot, region_coord key, refusal_detail& error);

} // namespace khaoz::worlddata::tiles
