#pragma once

#include "worlddata/map/map_root.hpp"

#include <span>
#include <string>
#include <string_view>

namespace map_root_trace {

/// The answer row of one file, in the form of the managed MapRootReference.
[[nodiscard]] std::string answer(std::string_view bytes, khaoz::worlddata::map::root_form form,
                                 std::span<const std::string_view> feature_types = {});

} // namespace map_root_trace
