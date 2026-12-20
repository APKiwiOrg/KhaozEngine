#pragma once

#include "patch.hpp"

namespace khaoz::worlddata::tiles {

struct catalog_request {
    document& owner;
    uint64_t lineage;
    khaoz_tiles_publication_info& info;
    refusal_detail& error;
};

[[nodiscard]] khaoz_status begin_catalog(const catalog_request& request, uint32_t count);
[[nodiscard]] khaoz_status append_catalog(const catalog_request& request, const fp::FpScope& scope, uint32_t ordinal,
                                          const khaoz_tiles_catalog_source* input);
void abort_catalog(document& owner, uint64_t lineage);
[[nodiscard]] khaoz_status finish_catalog(const catalog_request& request);
[[nodiscard]] khaoz_status copy_catalog(const version& snapshot, const khaoz_tiles_read_context& context,
                                        const khaoz_tiles_catalog_buffers& buffers, khaoz_tiles_catalog_counts& counts,
                                        refusal_detail& error);

} // namespace khaoz::worlddata::tiles
