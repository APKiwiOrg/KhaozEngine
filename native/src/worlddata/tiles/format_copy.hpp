#pragma once

#include "../store/document.hpp"
#include "region_read.hpp"

namespace khaoz::worlddata::tiles {

[[nodiscard]] khaoz_status stage_manifest(document& owner, const fp::FpScope& scope, uint64_t lineage,
                                          manifest_input input, khaoz_tiles_publication_info& info,
                                          refusal_detail& error);
[[nodiscard]] khaoz_status stage_region(document& owner, const fp::FpScope& scope, uint64_t lineage, region_input input,
                                        khaoz_tiles_publication_info& info, refusal_detail& error);

[[nodiscard]] khaoz_status copy_manifest(const version& snapshot, const khaoz_tiles_manifest_buffers& buffers,
                                         khaoz_tiles_manifest_counts& counts, refusal_detail& error);
[[nodiscard]] khaoz_status copy_region(const version& snapshot, region_coord key,
                                       const khaoz_tiles_region_buffers& buffers, khaoz_tiles_region_counts& counts,
                                       refusal_detail& error);

} // namespace khaoz::worlddata::tiles
