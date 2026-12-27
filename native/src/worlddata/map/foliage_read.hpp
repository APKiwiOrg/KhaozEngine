#pragma once

#include "foliage_json.hpp"

namespace khaoz::worlddata::map::foliage {

inline constexpr std::array<std::string_view, 27> layer_names{"payloadVersion",
                                                              "id",
                                                              "support",
                                                              "originX",
                                                              "originZ",
                                                              "cellSize",
                                                              "width",
                                                              "depth",
                                                              "rowDirection",
                                                              "seed",
                                                              "spacing",
                                                              "scaleMin",
                                                              "scaleMax",
                                                              "rootOffset",
                                                              "models",
                                                              "allowedVisibleMaterials",
                                                              "materials",
                                                              "policy",
                                                              "excludeIndoors",
                                                              "excludeSolidObjects",
                                                              "doorClearance",
                                                              "edgeFade",
                                                              "compatibilityOrdinals",
                                                              "clearanceRules",
                                                              "exceptionMasks",
                                                              "ownerSupports",
                                                              "chunks"};

/// The staged objects can be written only once every layer's list count has been checked.
enum class layer_field : std::uint8_t {
    payload_version,
    id,
    support,
    origin_x,
    origin_z,
    cell_size,
    width,
    depth,
    row_direction,
    seed,
    spacing,
    scale_min,
    scale_max,
    root_offset,
    models,
    allowed_materials,
    materials,
    policy,
    exclude_indoors,
    exclude_solid_objects,
    door_clearance,
    edge_fade,
    ordinals,
    rules,
    masks,
    owners,
    chunks
};
class layer_object : public object<layer_names.size()> {
  public:
    layer_object(const json_value& value, const location& at) : object(value, at, layer_names) {}
    [[nodiscard]] const json_value& operator[](layer_field field) const {
        return object::operator[](static_cast<std::size_t>(field));
    }
};
struct layer_counts {
    std::size_t models;
    std::size_t allowed_materials;
    std::size_t materials;
    std::size_t ordinals;
    std::size_t rules;
    std::size_t masks;
    std::size_t owners;
    std::size_t chunks;
};

[[nodiscard]] layer_counts check_lists(const layer_object& fields, const location& at);
[[nodiscard]] layer read_layer(const layer_object& fields, const layer_counts& count, location at, const values& read);
void read_inline_chunks(layer& result, const json_value& array, std::size_t count, const location& at,
                        const values& read, section_text text);
struct stored_members {
    const json_value& layers;
    const json_value& packs;
};

void read_stored(stored_members members, std::span<const layer_counts> counts, block& result, const values& read);
void validate_stored_layers(const block& value);

} // namespace khaoz::worlddata::map::foliage
