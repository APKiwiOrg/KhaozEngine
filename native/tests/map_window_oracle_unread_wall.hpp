#pragma once

#include "map_window_oracle.hpp"

namespace map_window_oracle {

[[nodiscard]] bool unread_wall_is_unreferenced(const map_effective_view& view, patch_key_view wall_patch);

} // namespace map_window_oracle
