#pragma once

#include "surface_storage.hpp"

namespace khaoz::worlddata::map {

/// Reads one regular foliage file with the manifest byte count, without allocating on a mismatch.
[[nodiscard]] surface_file_read read_foliage_pack_snapshot(const std::filesystem::path& path,
                                                           std::size_t expected_bytes, std::size_t max_bytes) noexcept;

} // namespace khaoz::worlddata::map
