#pragma once

#include "manifest_input.hpp"

#include <string>

namespace khaoz::worlddata::tiles {

struct prefab_file_rows {
    std::string rows;
};

[[nodiscard]] khaoz_status parse_prefab(manifest_input input, prefab_file_rows& result, refusal_detail& refusal);

} // namespace khaoz::worlddata::tiles
