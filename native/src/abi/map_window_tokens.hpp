#pragma once

#include "worlddata/map/window_owner.hpp"

namespace khaoz::worlddata::map {

/// Gives the rows of a whole window an owner and a token. A failure hands out no token and ends the rows.
[[nodiscard]] khaoz_status publish_window(std::unique_ptr<window_plant_rows> plants, std::uint64_t& token) noexcept;
[[nodiscard]] khaoz_status find_window(std::uint64_t token, std::shared_ptr<window_owner>& window) noexcept;
/// Ends the window for its caller. The shares of its chunks go on.
[[nodiscard]] khaoz_status release_window(std::uint64_t token) noexcept;

} // namespace khaoz::worlddata::map
