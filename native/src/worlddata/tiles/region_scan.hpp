#pragma once

#include <optional>
#include <string>
#include <string_view>

namespace khaoz::worlddata::tiles {

/// First failure on the serializer's read stack, or nothing when it reads the whole file.
[[nodiscard]] std::optional<std::string> region_failure_path(std::string_view bytes);
[[nodiscard]] std::optional<std::string> prefab_failure_path(std::string_view bytes);

} // namespace khaoz::worlddata::tiles
