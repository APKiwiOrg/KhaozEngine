#pragma once

#include "map_root.hpp"
#include "root_surfaces.hpp"
#include "typed_value.hpp"

#include <exception>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

/// What both digests are written from, after every value of the root is checked.
struct digest_source {
    /// The members of MapDocument by their place in the type table.
    std::vector<std::optional<json_value>> found;
    root_blocks blocks;
    const map_root* borrowed_root = nullptr;
    std::vector<surface_row> surfaces;
    /// The surfaces whose patches are only known to a directory page that is not read, sorted.
    std::vector<std::string_view> stored_surfaces;
    float sculpt_cell_size = 0.5F;
    std::span<const surface_patch> patches;
    std::span<const patch_digest_result> patch_digests;
};

/// The MapDocument member of the type table with this name, and its value in the file.
[[nodiscard]] std::optional<json_value> root_value(const digest_source& source, std::string_view name);

struct digest_refusal_error final : std::exception {
    explicit digest_refusal_error(const refusal& value) noexcept : detail(value) {}

    refusal detail;
};

/// Each digest carries its own refusal, because C# copies the prefab set for the native one only.
[[nodiscard]] root_digest manifest_digest_of(const digest_source& source, value_reading& reading);
[[nodiscard]] root_digest native_digest_of(const digest_source& source, value_reading& reading);

/// The complete document fingerprint with foliage, stored surface digests and display metadata omitted.
[[nodiscard]] std::string source_fingerprint(const map_root& root, std::span<const root_tile> tiles,
                                             std::span<const std::size_t> empty_tiles,
                                             std::span<const patch_digest> patches, value_reading& reading);
/// Hashes a resident document's globals as a scene manifest, with its patch lists removed.
[[nodiscard]] std::variant<std::string, refusal> scene_metadata_root_digest(const map_root& root,
                                                                            const fp::FpScope& scope) noexcept;

} // namespace khaoz::worlddata::map
