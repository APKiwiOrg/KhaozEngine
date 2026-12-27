#pragma once

#include "map_root.hpp"

#include <optional>
#include <string>
#include <vector>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata::map {

struct value_reading;

/// One checked surface of the file, or nothing for a null element.
struct surface_row {
    std::optional<json_value> value;
    std::optional<root_surface> surface;
};

[[nodiscard]] std::vector<surface_row> read_surfaces(const std::optional<json_value>& surfaces);
/// C#'s SurfaceDigest of a surface with no patch, nothing where C# fails on it.
[[nodiscard]] std::optional<std::string> empty_surface_digest(const root_surface& surface,
                                                              const fp::FpScope& document_fp);
/// SHA-256 of the prefix followed by the body, as lowercase hex.
[[nodiscard]] std::string hex_digest(std::string_view prefix, std::string_view body);

} // namespace khaoz::worlddata::map
