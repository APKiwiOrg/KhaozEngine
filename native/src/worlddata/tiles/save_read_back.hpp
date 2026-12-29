#pragma once

#include "manifest_write.hpp"

namespace khaoz::worlddata::tiles {

[[nodiscard]] bool matches_manifest_read_back(const version& snapshot, const save_rows& rows, const manifest& saved);
[[nodiscard]] std::string encode_manifest_metadata(const manifest& value);
[[nodiscard]] khaoz_status check_saved_manifest(const version& snapshot, const save_rows& rows, const manifest& loaded,
                                                std::string_view source, refusal_detail& refusal);
[[nodiscard]] khaoz_status check_saved_region(const region_block& authored, const region_block& loaded,
                                              std::string_view source, refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
