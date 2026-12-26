#pragma once

#include "file_write.hpp"

#include <optional>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::tiles {

/// What a save knows and a version does not.
struct save_rows {
    /// At most one for each known region. A region that is not resident needs one, and its text goes into the file as
    /// it is. A resident region without one has the hash of the file that write_region_file gives.
    std::vector<manifest_region> hashes;
    /// The markers of the manifest that the save replaces.
    std::vector<std::optional<manifest_marker>> markers;
};

/// Rows of the fields 9 and 10 with the fields 12 to 22 of the manifest rows. False when they are malformed.
[[nodiscard]] bool decode_save_rows(std::string_view bytes, save_rows& value);

/// The bytes of world.json, with the header, the foliage and the clearance of the version. It throws write_refused, and
/// std::invalid_argument for a hash of a region that is unknown or already has one.
[[nodiscard]] std::string write_manifest_file(const version& snapshot, const save_rows& rows, refusal_detail& error);

} // namespace khaoz::worlddata::tiles
