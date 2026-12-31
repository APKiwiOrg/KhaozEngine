#pragma once

#include "root_block.hpp"

#include <array>
#include <compare>
#include <cstddef>
#include <cstdint>
#include <functional>
#include <optional>
#include <set>
#include <string>
#include <string_view>
#include <vector>

namespace khaoz::worlddata::map {

namespace foliage {

inline constexpr std::int32_t chunk_size = 32;
inline constexpr std::int32_t density_bytes = chunk_size * chunk_size;
inline constexpr std::int32_t max_extent = 1'048'576;
inline constexpr std::int32_t max_chunks = 16'384;
inline constexpr std::int32_t max_document_chunks = 65'536;
inline constexpr std::int32_t max_layers = 256;
inline constexpr std::int32_t max_models = 256;
inline constexpr std::int32_t max_materials = 65'535;
inline constexpr std::int32_t max_rules = 4096;
inline constexpr std::int32_t max_masks = 4096;
inline constexpr std::int32_t max_owners = 65'536;
inline constexpr std::int32_t max_regions = 4096;
inline constexpr std::int32_t max_section_bytes = 134'217'728;
inline constexpr std::int32_t max_density_token_chars = 1368;

enum class support_kind : std::uint8_t { surface, space };
enum class row_direction : std::uint8_t { positive_z, negative_z };
enum class material_kind : std::uint8_t { ordinary, water };
enum class clearance_kind : std::uint8_t { solid, door, roof_above };
enum class reference_scope : std::uint8_t { local, world };
enum class child_kind : std::uint8_t {
    placement,
    surface,
    record,
    storey,
    water_medium,
    water_body,
    light,
    marker,
    roof_link,
    roof_group
};

inline constexpr std::array<std::string_view, 2> support_names{"Surface", "Space"};
inline constexpr std::array<std::string_view, 2> direction_names{"PositiveZ", "NegativeZ"};
inline constexpr std::array<std::string_view, 2> material_names{"Ordinary", "Water"};
inline constexpr std::array<std::string_view, 3> clearance_names{"Solid", "Door", "RoofAbove"};
inline constexpr std::array<std::string_view, 2> scope_names{"Local", "World"};
inline constexpr std::array<std::string_view, 10> child_names{
    "Placement", "Surface", "Record", "Storey", "WaterMedium", "WaterBody", "Light", "Marker", "RoofLink", "RoofGroup"};

struct coord {
    std::int32_t x;
    std::int32_t z;

    bool operator==(const coord&) const = default;
};

[[nodiscard]] bool before(coord left, coord right) noexcept;

struct binding {
    support_kind kind;
    std::string_view id;
    float reference_y = 0;
    float search_below = 0;
    float search_above = 0;
};

struct model {
    std::string_view asset_id;
    float weight;
};

struct material {
    std::uint16_t id;
    std::string_view resource_id;
    material_kind kind;
};

struct policy {
    std::string_view id;
    std::int32_t version;
    float normal_boundary_height;
};

struct compatibility_ordinal {
    std::string_view surface_id;
    std::int32_t ordinal;
};

struct rect {
    float min_x;
    float min_z;
    float max_x;
    float max_z;
};

struct owner_ref {
    reference_scope scope;
    child_kind kind;
    std::string_view id;

    auto operator<=>(const owner_ref&) const = default;
};

struct rule {
    std::string_view id;
    std::string_view asset_id;
    std::optional<std::string_view> placement_tag;
    clearance_kind kind;
    rect footprint;
};

struct mask {
    std::string_view id;
    owner_ref owner;
    binding support;
    clearance_kind kind;
    rect footprint;
};

struct owner_support {
    owner_ref owner;
    binding support;
};

using density = std::array<std::byte, density_bytes>;

struct chunk {
    coord key;
    digest256 sha256;
    std::size_t index;
};

struct stored_chunk {
    coord owner_region;
    std::vector<coord> regions;
    std::string_view pack_sha256;
    std::int32_t data_offset;
};

struct pack {
    std::string_view layer_id;
    coord region;
    std::string_view sha256;
    std::int32_t chunk_count;
    std::int32_t byte_length;
    std::size_t index;
};

struct layer {
    std::string_view id;
    binding support;
    float origin_x;
    float origin_z;
    float cell_size;
    std::int32_t width;
    std::int32_t depth;
    row_direction direction;
    std::int32_t seed;
    float spacing;
    float scale_min;
    float scale_max;
    float root_offset;
    std::vector<model> models;
    std::vector<std::uint16_t> allowed_materials;
    std::vector<material> materials;
    policy sampling;
    bool exclude_indoors;
    bool exclude_solid_objects;
    float door_clearance;
    float edge_fade;
    std::vector<compatibility_ordinal> ordinals;
    std::vector<rule> rules;
    std::vector<mask> masks;
    std::vector<owner_support> owners;
    std::vector<chunk> chunks;
    std::vector<density> densities;
    std::vector<stored_chunk> stored_chunks;
    /// Names the plant files of the layer in format 10. Zero in a map of an older format.
    std::int32_t number = 0;
};

class block final : public root_block {
  public:
    explicit block(bool stored) : stored(stored) {}

    void write(form_writer& out) const override;
    void write_storage(form_writer& out) const;
    [[nodiscard]] std::string_view intern(std::string_view value);

    const bool stored;
    std::vector<layer> layers;
    std::vector<pack> packs;

  private:
    void require_unique_chunks() const;

    std::set<std::string, std::less<>> text_;
};

void write_layer_projection(form_writer& out, const layer& raster, std::span<const chunk* const> candidates);

[[nodiscard]] std::unique_ptr<const block> read(const json_value& value, bool stored,
                                                std::size_t section_ceiling = max_section_bytes);

} // namespace foliage

[[nodiscard]] std::unique_ptr<const root_block> read_foliage(const json_value& value, std::string_view);
[[nodiscard]] std::unique_ptr<const root_block> read_stored_foliage(const json_value& value, std::string_view);

} // namespace khaoz::worlddata::map
