#pragma once

#include "../common/sha256.hpp"
#include "file_write.hpp"

namespace khaoz::worlddata::tiles {

/// Canonical region bytes before save-specific validation.
[[nodiscard]] std::string write_region_text(const region_block& body);
[[nodiscard]] digest256 hash_region_text(const region_block& body);

/// Checks the rules of a resident region without writing its file.
void check_region_write(const version& snapshot, region_coord key, refusal_detail& error);

/// The bytes of the file of one resident region: one line, trimmed and in the order of a save.
/// Refuses what no load would accept again. It throws write_refused.
[[nodiscard]] std::string write_region_file(const version& snapshot, region_coord key, refusal_detail& error);

[[nodiscard]] bool matches_region_read_back(const region_block& authored, const region_block& read);

} // namespace khaoz::worlddata::tiles
