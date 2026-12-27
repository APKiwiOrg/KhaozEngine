#pragma once

#include "json_value.hpp"

namespace khaoz::worlddata::map {

/// MapDocumentMembers.RequireUniqueMembers: an outer object is refused before the objects inside it.
void require_unique_members(const json_value& root);

/// The closed and required member check of MapDocumentMembers over a whole root, against C#'s schema.
void check_members(const json_value& root, bool manifest);

} // namespace khaoz::worlddata::map
