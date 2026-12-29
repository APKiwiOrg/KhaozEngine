#pragma once

#include "json_value.hpp"
#include "root_block.hpp"
#include "surface_pages.hpp"
#include "surface_patch.hpp"

#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace khaoz::worlddata::map {

namespace foliage {
class block;
}

/// A whole map in one file, or the manifest of a tiled one.
enum class root_form : std::uint8_t { document, manifest };

struct root_options {
    root_form form = root_form::document;
    /// The feature types the game registers, empty for the four of the engine.
    std::span<const std::string_view> feature_types;
    /// The folder of a manifest, normalized as C#'s MapTiledFile does it, which C# names for a tile listed twice.
    std::string_view source_directory{};
};

struct root_bounds {
    float min_x = 0;
    float min_z = 0;
    float max_x = 0;
    float max_z = 0;
};

struct root_rational {
    std::int32_t numerator = 0;
    std::int32_t denominator = 0;
};

struct root_frame {
    root_rational cell_unit;
    root_rational height_unit;
    std::int64_t row_direction = 0;
    std::int64_t datum = 0;
};

struct root_record_ref {
    std::optional<std::string> id;
    std::optional<surface_page_key> anchor;
};

struct root_indoor_span {
    std::optional<std::string> id;
    std::optional<root_record_ref> parent_space;
    std::int32_t lower_offset_units = 0;
    std::int32_t upper_offset_units = 0;
    std::vector<std::optional<std::string>> domain_tags;
};

/// A MapSurfaceRef as C# reads it, before any check of the whole document.
struct root_surface {
    std::optional<std::string> id;
    std::optional<root_frame> frame;
    std::int64_t role = 0;
    std::int64_t presence_policy = 0;
    std::optional<std::string> paint_target_surface_id;
    std::optional<root_indoor_span> indoor_span;
    std::optional<std::string> semantic_sha256;
    std::int32_t paint_priority = 0;
};

struct root_tile {
    std::int32_t x = 0;
    std::int32_t z = 0;
    std::string hash;
};

/// Why a root has no digest. It is never an empty or a wrong digest.
enum class no_digest : std::uint8_t {
    /// A value that C# cannot write, which its check of the whole document refuses.
    value_unwritable
};

struct digest_refusal {
    std::shared_ptr<const refusal> detail;
};

/// Hex digits, an unavailable digest, or the typed refusal from preparing its canonical input.
using root_digest = std::variant<std::string, no_digest, digest_refusal>;

class water_block;
class resource_transforms_block;
class building_intent_block;
class prefab_set_block;

/// The root of a map, read but not checked as a whole document.
class map_root {
  public:
    [[nodiscard]] std::int32_t version() const noexcept { return version_; }
    [[nodiscard]] const std::optional<std::string>& id() const noexcept { return id_; }
    [[nodiscard]] const std::optional<root_bounds>& bounds() const noexcept { return bounds_; }
    [[nodiscard]] float tile_size() const noexcept { return tile_size_; }
    [[nodiscard]] float sculpt_cell_size() const noexcept { return sculpt_cell_size_; }
    [[nodiscard]] std::span<const root_surface> surfaces() const noexcept { return surfaces_; }
    /// The patches that a whole-map file embeds, in the order of the file.
    [[nodiscard]] std::span<const surface_patch> patches() const noexcept { return patches_; }
    /// The digest of each of these patches, or why it has none.
    [[nodiscard]] std::span<const patch_digest_result> patch_digests() const noexcept { return patch_digests_; }
    /// Only a manifest has directory pages and tiles. The tiles are in (z, x) order.
    [[nodiscard]] std::span<const directory_page_ref> directory() const noexcept { return directory_; }
    [[nodiscard]] std::span<const root_tile> tiles() const noexcept { return tiles_; }
    [[nodiscard]] std::int32_t scheme_version() const noexcept { return scheme_version_; }
    [[nodiscard]] bool unknown_feature() const noexcept { return unknown_feature_; }
    [[nodiscard]] const foliage::block* foliage() const noexcept;
    [[nodiscard]] std::optional<std::int64_t> support_recipe() const noexcept;
    [[nodiscard]] const water_block* water() const noexcept;
    [[nodiscard]] const resource_transforms_block* resource_transforms() const noexcept;
    [[nodiscard]] const building_intent_block* building_intent() const noexcept;
    [[nodiscard]] const prefab_set_block* prefabs() const noexcept;
    [[nodiscard]] const root_block* converter_block(std::string_view name) const noexcept;
    /// The place of a root member in the text, found as C# finds a property.
    [[nodiscard]] std::optional<json_value> member(std::string_view name) const;
    /// C#'s OfManifest.
    [[nodiscard]] const root_digest& manifest_digest() const noexcept { return manifest_digest_; }
    /// C#'s native root digest, kemap/native-root/2.
    [[nodiscard]] const root_digest& native_digest() const noexcept { return native_digest_; }

  private:
    friend struct root_reader;

    std::string text_;
    json_spans spans_;
    root_blocks blocks_;
    std::int32_t version_ = 0;
    std::optional<std::string> id_;
    std::optional<root_bounds> bounds_;
    float tile_size_ = 0;
    float sculpt_cell_size_ = 0;
    std::vector<root_surface> surfaces_;
    std::vector<surface_patch> patches_;
    std::vector<patch_digest_result> patch_digests_;
    std::vector<directory_page_ref> directory_;
    std::vector<root_tile> tiles_;
    std::int32_t scheme_version_ = 0;
    bool unknown_feature_ = false;
    root_digest manifest_digest_ = no_digest::value_unwritable;
    root_digest native_digest_ = no_digest::value_unwritable;
};

using map_root_result = std::variant<std::shared_ptr<const map_root>, refusal>;

/// The largest map.json or one-file map that is read, as MapDocumentLimits.MaxRootBytes.
inline constexpr std::size_t max_map_root_bytes = std::size_t{128} * 1024 * 1024;

/// The most objects and lists of such a file, as MapDocumentLimits.MaxRootContainers.
inline constexpr std::size_t max_map_root_containers = 4'194'304;

/// Reads map.json as C# does, or returns C#'s first refusal. No exception leaves it.
[[nodiscard]] map_root_result read_map_root(std::string_view file, const root_options& options = {}) noexcept;
[[nodiscard]] map_root_result read_map_root(std::string_view file, const root_options& options,
                                            std::string_view source_path) noexcept;

} // namespace khaoz::worlddata::map
