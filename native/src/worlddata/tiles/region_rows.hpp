#pragma once

#include "region.hpp"

namespace khaoz::worlddata::tiles {

[[nodiscard]] bool canonical_writable(const region_block& value);
[[nodiscard]] std::string encode_region_rows(const region_block& value);
[[nodiscard]] bool decode_region_rows(std::string_view bytes, region_block& value, std::uint64_t& revision);

} // namespace khaoz::worlddata::tiles
