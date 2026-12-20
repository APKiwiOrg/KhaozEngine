#pragma once

#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::tiles {

/// How the managed region reader takes a file's bytes.
struct region_reading {
    /// JSON path of its first failure, or nothing when it reads the whole file.
    std::optional<std::string> failure;
    /// String text it passes without decoding, as views into the bytes.
    std::vector<std::string_view> unread;
};

/// Follows the managed region reader over these bytes without building a region.
[[nodiscard]] region_reading follow_region_reader(std::string_view bytes);

} // namespace khaoz::worlddata::tiles
