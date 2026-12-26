#pragma once

#include "file_write.hpp"

#include <vector>

namespace khaoz::worlddata::tiles {

/// The markers of the whole world by name, in the order of its UTF-16 units. Every resident region gives its own
/// markers. A carried row counts only for a known region that is not resident, and loses its name to a resident one.
/// The rows belong to the version and to the carried ones. It throws write_refused.
[[nodiscard]] std::vector<const manifest_marker*>
index_markers(const version& snapshot, const std::vector<manifest_marker>& carried, refusal_detail& error);

} // namespace khaoz::worlddata::tiles
