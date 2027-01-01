#pragma once

#include "folder_budget.hpp"
#include "folder_settings.hpp"
#include "map_root.hpp"

#include <memory>

namespace khaoz::worlddata::map {

/// What map.json of a folder says, in the types of format 9 and without anything that stands in a square. The budget
/// keeps the charge for it. Throws folder_refused.
[[nodiscard]] std::shared_ptr<const map_root> root_of_settings(const folder_settings& settings, folder_budget& budget);

} // namespace khaoz::worlddata::map
