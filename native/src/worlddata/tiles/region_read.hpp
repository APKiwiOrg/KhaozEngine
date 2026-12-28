#pragma once

#include "region.hpp"

#include <string_view>

namespace khaoz::worlddata::tiles {

struct region_input {
    std::string_view bytes;
    std::string_view source_name;
    region_coord requested;
    bool disk_limits = false;
};

[[nodiscard]] khaoz_status parse_region(const fp::FpScope& scope, const region_input& input,
                                        const manifest_entry& entry, std::int32_t planes, region_block& result,
                                        refusal_detail& refusal);
[[nodiscard]] khaoz_status decode_region_body(const fp::FpScope& scope, const region_input& input, std::int32_t planes,
                                              region_block& result, refusal_detail& refusal);
[[nodiscard]] khaoz_status check_region_file_placement_edge(const region_input& input, refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
