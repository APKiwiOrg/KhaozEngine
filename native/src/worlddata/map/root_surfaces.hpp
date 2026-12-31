#pragma once

#include "map_root.hpp"

#include "../common/sha256.hpp"

#include <optional>
#include <string>
#include <string_view>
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
/// The digest of one patch of a surface, as C#'s SemanticSha256 gives it.
struct patch_digest {
    patch_key_view key;
    digest256 sha256;
};

/// The refusal that C#'s SurfaceDigest gives a surface before it hashes anything, if it gives one.
[[nodiscard]] std::optional<refusal> surface_digest_refusal(const root_surface& surface);
/// The patches of one surface as its digest writes them, given in any order.
[[nodiscard]] std::string patch_list_text(std::vector<patch_digest> patches, const fp::FpScope& document_fp);
/// C#'s SurfaceDigest, nothing where C# fails on the surface. The patches are the patch_list_text of its id.
[[nodiscard]] std::optional<std::string> surface_digest(const root_surface& surface, std::string_view patches,
                                                        const fp::FpScope& document_fp);
[[nodiscard]] std::string hex_text(std::span<const std::byte> digest);
/// A hash that has taken the domain prefix of a digest.
[[nodiscard]] sha256_stream digest_stream(std::string_view prefix);

} // namespace khaoz::worlddata::map
