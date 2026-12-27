#pragma once

#include "file_write.hpp"

#include <optional>
#include <vector>

namespace khaoz::worlddata::tiles {

/// The markers of the whole world by name, in the order of its UTF-16 units. Every resident region gives its own
/// markers. A carried row counts only for a known region that is not resident, and loses its name to a resident one.
/// Throws write_refused for invalid marker rows and invalid_manifest_row for malformed UTF-8 names.
[[nodiscard]] std::vector<const manifest_marker*>
index_markers(const version& snapshot, const std::vector<std::optional<manifest_marker>>& carried,
              refusal_detail& error);

} // namespace khaoz::worlddata::tiles
