#pragma once

#include "map_random_damage.hpp"
#include "worlddata/map/folder_convert.hpp"
#include "worlddata/map/folder_page_set.hpp"

#include <cstdint>
#include <optional>
#include <span>
#include <string_view>

namespace map_random {

class old_map;

[[nodiscard]] std::optional<std::string_view>
check_page_contracts(const old_map& old, std::span<const khaoz::worlddata::map::written_file> files,
                     std::uint64_t seed);

[[nodiscard]] std::optional<std::string_view> check_resting(const damaged_map& edit,
                                                            const khaoz::worlddata::map::converted_folder& converted);

} // namespace map_random
