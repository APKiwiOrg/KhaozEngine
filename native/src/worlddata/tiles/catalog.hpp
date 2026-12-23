#pragma once

#include "../store/block.hpp"
#include "manifest_input.hpp"
#include "manifest_text.hpp"
#include "read_types.hpp"

#include <cstddef>
#include <functional>
#include <map>
#include <string>
#include <string_view>
#include <unordered_map>

namespace khaoz::fp {
class FpScope;
}

namespace khaoz::worlddata {
class version;
}

namespace khaoz::worlddata::tiles {

struct catalog_source {
    std::string_view text, name;
    bool is_file;
};

struct catalog_feather {
    std::optional<float> width_metres, breakup;
};

struct catalog_steep {
    std::uint16_t material = 0;
    std::optional<float> from_degrees, to_degrees;
};

struct catalog_material {
    std::uint16_t key = 0;
    manifest_text source_name;
    bool is_file = false;
    std::uint16_t id = 0;
    nullable_manifest_text name = std::string{}, color = std::string("#ffffff");
    nullable_manifest_text texture, normal_texture, roughness_texture, height_texture;
    std::optional<float> height_blend_sharpness;
    std::optional<catalog_feather> feather;
    anti_tiling tiling = anti_tiling::none;
    material_kind kind = material_kind::ground;
    std::optional<float> tiles_per_metre;
    std::optional<catalog_steep> steep;
};

struct catalog_surface {
    float height = 0;
    std::optional<float> min_x, max_x, min_z, max_z;
};

struct catalog_box {
    float min_x = 0, max_x = 0, min_y = 0, max_y = 0, min_z = 0, max_z = 0, yaw_degrees = 0;
};

struct catalog_archetype {
    manifest_text key, source_name;
    bool is_file = false;
    nullable_manifest_text id = std::string{}, name = std::string{}, mesh_ref = std::string{}, lod_mesh_ref;
    std::int32_t size_x = 1, size_z = 1;
    collision_kind collision = collision_kind::none;
    bool is_roof = false, interactive = false;
    float yaw_offset_degrees = 0;
    std::optional<manifest_text_rows> tags;
    std::optional<std::vector<std::optional<catalog_surface>>> walk_surfaces;
    std::optional<float> collision_height;
    std::optional<std::vector<std::optional<catalog_box>>> collision_boxes;
};

/// Well-formed UTF-8 that compares and hashes as the UTF-16 units of its ordinal key, without building them.
struct utf8_key {
    std::string_view bytes;

    [[nodiscard]] bool operator==(std::u16string_view units) const noexcept;
};

struct ordinal_hash {
    using is_transparent = void;
    [[nodiscard]] std::size_t operator()(std::u16string_view units) const noexcept;
    [[nodiscard]] std::size_t operator()(utf8_key key) const noexcept;
};

struct catalog_data {
    std::vector<catalog_material> materials;
    std::vector<catalog_archetype> archetypes;
    std::map<std::uint16_t, std::size_t> material_index;
    std::unordered_map<std::u16string, std::size_t, ordinal_hash, std::equal_to<>> archetype_index;
};

struct catalog_block final : block {
    [[nodiscard]] const catalog_data& rows() const noexcept { return rows_; }

  private:
    friend bool decode_catalog_rows(std::string_view, catalog_block&);
    friend khaoz_status parse_catalog(const fp::FpScope&, const catalog_source&, catalog_block&, refusal_detail&);
    friend khaoz_status merge_source(catalog_block&, const catalog_block&, refusal_detail&);
    enum class origin : std::uint8_t { empty, validated, merged, effective };
    origin origin_ = origin::empty;
    catalog_data rows_;
};

[[nodiscard]] khaoz_status parse_catalog(const fp::FpScope& scope, const catalog_source& source, catalog_block& result,
                                         refusal_detail& refusal);
[[nodiscard]] khaoz_status merge_source(catalog_block& target, const catalog_block& source, refusal_detail& refusal);
[[nodiscard]] const catalog_block* catalog(const version& snapshot);

} // namespace khaoz::worlddata::tiles
