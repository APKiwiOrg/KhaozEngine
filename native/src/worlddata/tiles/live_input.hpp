#pragma once

#include "abi/tiles_live_wire.hpp"
#include "catalog.hpp"

namespace khaoz::worlddata::tiles {

struct live_region {
    region_coord coord;
    std::optional<region_block> body;
    std::optional<std::string> canonical;
};

struct patch_image {
    std::optional<manifest> header;
    block_action catalog_action = block_action::keep;
    std::optional<catalog_block> catalog;
    bool all_residents = false;
    std::vector<live_region> regions;
};

[[nodiscard]] khaoz_status decode_live(const fp::FpScope& scope, live_view input, patch_image& result,
                                       refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
