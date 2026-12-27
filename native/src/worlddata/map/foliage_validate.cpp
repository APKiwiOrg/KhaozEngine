#include "foliage_read.hpp"

#include "patch_text.hpp"

#include <algorithm>
#include <array>
#include <bitset>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <limits>
#include <optional>
#include <set>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map::foliage {
namespace {

[[noreturn]] void reject(const refusal& detail) { surface_detail::reject_surface(detail); }

class layer_validation {
  public:
    explicit layer_validation(const layer& row) : row_(row) {}
    void check() const;

  private:
    [[nodiscard]] refusal error(reason code, std::string_view path) const {
        return refusal(code).field_path(path).layer_id(row_.id);
    }

    [[nodiscard]] refusal item(reason code, std::string_view list, std::size_t index,
                               std::string_view field = {}) const;
    void check_binding(const binding& value, std::string path, std::optional<std::size_t> index = {},
                       std::optional<std::string_view> id = {}) const;
    void check_owner(const owner_ref& owner, std::string_view list, std::size_t index) const;
    void check_rect(const rect& area, std::string_view list, std::size_t index, std::string_view id) const;
    void check_models() const;
    void check_materials() const;
    void check_ordinals() const;
    void check_clearance() const;
    void check_chunks() const;

    const layer& row_;
};

std::string item_path(std::string_view list, std::size_t index, std::string_view field = {}) {
    auto path = std::string(list).append("[").append(std::to_string(index)).append("]");
    if (!field.empty())
        path.append(".").append(field);
    return path;
}

refusal layer_validation::item(reason code, std::string_view list, std::size_t index, std::string_view field) const {
    return error(code, item_path(list, index, field)).index(static_cast<std::int32_t>(index));
}

void layer_validation::check_binding(const binding& value, std::string path, std::optional<std::size_t> index,
                                     std::optional<std::string_view> id) const {
    const bool surface = value.kind == support_kind::surface;
    const auto detail = [&](reason code, std::string_view field) {
        auto result = error(code, path.append(".").append(field)).subject_kind("support binding");
        if (index)
            result.index(static_cast<std::int32_t>(*index));
        if (id)
            result.entity_id(*id);
        if (surface)
            result.surface_id(value.id);
        else
            result.space_id(value.id);
        return result;
    };
    if (blank(value.id))
        reject(detail(reason::schema_value_required, surface ? "surfaceId" : "spaceId"));
    if (value.search_below < 0 || value.search_above < 0) {
        const bool below = value.search_below < 0;
        reject(detail(reason::value_outside_range, below ? "searchBelow" : "searchAbove")
                   .actual_number(below ? value.search_below : value.search_above)
                   .minimum_number(0));
    }
}

void layer_validation::check() const {
    check_binding(row_.support, "Support");
    if (row_.cell_size <= 0)
        reject(error(reason::value_outside_range, "CellSize").actual_number(row_.cell_size).minimum_number(0));
    const bool width_bad = row_.width < 1 || row_.width > max_extent;
    if (width_bad || row_.depth < 1 || row_.depth > max_extent)
        reject(error(reason::value_outside_range, width_bad ? "Width" : "Depth")
                   .actual_integer(width_bad ? row_.width : row_.depth)
                   .minimum_integer(1)
                   .maximum_integer(max_extent));
    if (row_.direction != row_direction::positive_z)
        reject(error(reason::schema_enum_unsupported, "RowDirection")
                   .enum_type("MapRowDirection")
                   .actual_integer(static_cast<std::int64_t>(row_.direction)));
    if (row_.spacing <= 0)
        reject(error(reason::value_outside_range, "Spacing").actual_number(row_.spacing).minimum_number(0));
    if (row_.scale_min <= 0)
        reject(error(reason::value_outside_range, "ScaleMin")
                   .actual_number(row_.scale_min)
                   .minimum_number(0)
                   .maximum_number(row_.scale_max));
    if (row_.scale_max < row_.scale_min)
        reject(error(reason::bounds_invalid, "ScaleMax")
                   .actual_number(row_.scale_max)
                   .minimum_number(row_.scale_min)
                   .maximum_number(row_.scale_max));
    if (row_.door_clearance < 0)
        reject(
            error(reason::value_outside_range, "DoorClearance").actual_number(row_.door_clearance).minimum_number(0));
    if (row_.edge_fade < 0)
        reject(error(reason::value_outside_range, "EdgeFade").actual_number(row_.edge_fade).minimum_number(0));
    constexpr std::string_view legacy_policy = "legacy-tile";
    if (row_.sampling.id != legacy_policy)
        reject(error(row_.sampling.id.empty() ? reason::schema_value_required : reason::foliage_policy_unsupported,
                     "Policy.Id")
                   .policy_id(row_.sampling.id)
                   .expected_policy_id(legacy_policy));
    if (row_.sampling.version != 1)
        reject(error(reason::schema_payload_version_unsupported, "Policy.Version")
                   .policy_id(row_.sampling.id)
                   .expected_policy_id(legacy_policy)
                   .actual_version(row_.sampling.version)
                   .supported_versions({1}));
    check_models();
    check_materials();
    check_ordinals();
    check_clearance();
    check_chunks();
}

void layer_validation::check_models() const {
    if (row_.models.empty())
        reject(error(reason::value_outside_range, "Models")
                   .actual_count(0)
                   .minimum_integer(1)
                   .maximum_integer(max_models)
                   .budget("models")
                   .limit(max_models));
    std::set<std::string_view> ids;
    float total = 0;
    for (std::size_t index = 0; index < row_.models.size(); ++index) {
        const auto& model = row_.models[index];
        if (model.asset_id.empty())
            reject(item(reason::schema_value_required, "Models", index, "AssetId").asset_id(model.asset_id));
        if (!ids.insert(model.asset_id).second)
            reject(item(reason::identity_duplicate, "Models", index, "AssetId")
                       .asset_id(model.asset_id)
                       .subject_kind("foliage model"));
        if (model.weight <= 0)
            reject(item(reason::value_outside_range, "Models", index, "Weight")
                       .asset_id(model.asset_id)
                       .actual_number(model.weight)
                       .minimum_number(0));
        total += model.weight;
    }
    if (!std::isfinite(total))
        reject(error(reason::work_capacity_exceeded, "Models.Weight")
                   .budget("model weights")
                   .actual_count(static_cast<std::int64_t>(row_.models.size()))
                   .actual_number(total)
                   .maximum_number(std::numeric_limits<float>::max()));
}

void layer_validation::check_materials() const {
    constexpr auto max_id = std::numeric_limits<std::uint16_t>::max();
    std::bitset<static_cast<std::size_t>(max_id) + 1> declared;
    for (std::size_t index = 0; index < row_.materials.size(); ++index) {
        const auto& material = row_.materials[index];
        if (material.id == 0)
            reject(item(reason::value_outside_range, "Materials", index, "Id")
                       .actual_integer(0)
                       .resource_id(material.resource_id)
                       .minimum_integer(1)
                       .maximum_integer(max_id));
        if (declared[material.id])
            reject(item(reason::identity_duplicate, "Materials", index, "Id")
                       .actual_integer(material.id)
                       .resource_id(material.resource_id)
                       .subject_kind("foliage material"));
        declared.set(material.id);
        if (material.resource_id.empty())
            reject(item(reason::schema_value_required, "Materials", index, "ResourceId")
                       .actual_integer(material.id)
                       .resource_id(material.resource_id));
    }
    for (std::size_t index = 0; index < row_.allowed_materials.size(); ++index) {
        const auto id = row_.allowed_materials[index];
        if (index > 0 && id <= row_.allowed_materials[index - 1])
            reject(item(reason::order_invalid, "AllowedVisibleMaterials", index)
                       .actual_integer(id)
                       .previous_integer(row_.allowed_materials[index - 1]));
        if (!declared[id])
            reject(item(reason::reference_missing, "AllowedVisibleMaterials", index)
                       .actual_integer(id)
                       .subject_kind("visible material"));
    }
}

void layer_validation::check_ordinals() const {
    std::set<std::string_view> ids;
    for (std::size_t index = 0; index < row_.ordinals.size(); ++index) {
        const auto& row = row_.ordinals[index];
        if (row.surface_id.empty())
            reject(item(reason::schema_value_required, "CompatibilityOrdinals", index, "SurfaceId")
                       .surface_id(row.surface_id));
        if (!ids.insert(row.surface_id).second)
            reject(item(reason::identity_duplicate, "CompatibilityOrdinals", index, "SurfaceId")
                       .surface_id(row.surface_id)
                       .subject_kind("compatibility ordinal"));
        if (row.ordinal < 0)
            reject(item(reason::value_outside_range, "CompatibilityOrdinals", index, "Ordinal")
                       .surface_id(row.surface_id)
                       .actual_integer(row.ordinal)
                       .minimum_integer(0));
    }
}

void layer_validation::check_owner(const owner_ref& owner, std::string_view list, std::size_t index) const {
    const auto detail = [&](reason code) {
        return item(code, list, index, "Owner")
            .entity_id(owner.id)
            .child_kind(static_cast<std::uint8_t>(owner.kind))
            .reference_scope(static_cast<std::uint8_t>(owner.scope))
            .expected_reference_scope(static_cast<std::uint8_t>(reference_scope::world))
            .subject_kind("foliage owner");
    };
    if (owner.scope != reference_scope::world)
        reject(detail(reason::authored_ownership_mismatch));
    constexpr std::array accepted{child_kind::placement, child_kind::surface, child_kind::record, child_kind::marker};
    if (std::ranges::find(accepted, owner.kind) == accepted.end())
        reject(detail(reason::authored_reference_kind_invalid));
    if (owner.id.empty())
        reject(detail(reason::schema_value_required));
}

void layer_validation::check_rect(const rect& area, std::string_view list, std::size_t index,
                                  std::string_view id) const {
    const bool x = area.max_x <= area.min_x;
    if (x || area.max_z <= area.min_z) {
        const auto min = x ? area.min_x : area.min_z;
        const auto max = x ? area.max_x : area.max_z;
        reject(item(reason::bounds_invalid, list, index, x ? "Footprint.MaxX" : "Footprint.MaxZ")
                   .entity_id(id)
                   .actual_number(max)
                   .minimum_number(min)
                   .maximum_number(max));
    }
}

void layer_validation::check_clearance() const {
    std::set<std::string_view> rules;
    for (std::size_t index = 0; index < row_.rules.size(); ++index) {
        const auto& rule = row_.rules[index];
        if (rule.id.empty())
            reject(item(reason::schema_value_required, "ClearanceRules", index, "Id").entity_id(rule.id));
        if (!rules.insert(rule.id).second)
            reject(item(reason::identity_duplicate, "ClearanceRules", index, "Id")
                       .entity_id(rule.id)
                       .subject_kind("clearance rule"));
        if (rule.asset_id.empty())
            reject(item(reason::schema_value_required, "ClearanceRules", index, "AssetId")
                       .entity_id(rule.id)
                       .asset_id(rule.asset_id));
        if (rule.placement_tag && rule.placement_tag->empty())
            reject(item(reason::schema_value_required, "ClearanceRules", index, "PlacementTag")
                       .entity_id(rule.id)
                       .actual_text(*rule.placement_tag));
        check_rect(rule.footprint, "ClearanceRules", index, rule.id);
    }
    std::set<std::string_view> masks;
    for (std::size_t index = 0; index < row_.masks.size(); ++index) {
        const auto& mask = row_.masks[index];
        if (mask.id.empty())
            reject(item(reason::schema_value_required, "ExceptionMasks", index, "Id").entity_id(mask.id));
        if (!masks.insert(mask.id).second)
            reject(item(reason::identity_duplicate, "ExceptionMasks", index, "Id")
                       .entity_id(mask.id)
                       .subject_kind("exception mask"));
        check_owner(mask.owner, "ExceptionMasks", index);
        check_binding(mask.support, item_path("ExceptionMasks", index, "Support"), index, mask.id);
        check_rect(mask.footprint, "ExceptionMasks", index, mask.id);
    }
    std::set<owner_ref> owners;
    for (std::size_t index = 0; index < row_.owners.size(); ++index) {
        const auto& value = row_.owners[index];
        check_owner(value.owner, "OwnerSupports", index);
        if (!owners.insert(value.owner).second)
            reject(item(reason::identity_duplicate, "OwnerSupports", index, "Owner")
                       .entity_id(value.owner.id)
                       .child_kind(static_cast<std::uint8_t>(value.owner.kind))
                       .reference_scope(static_cast<std::uint8_t>(value.owner.scope))
                       .subject_kind("owner support"));
        check_binding(value.support, item_path("OwnerSupports", index, "Support"), index, value.owner.id);
    }
}

void layer_validation::check_chunks() const {
    const auto columns = (row_.width + chunk_size - 1) / chunk_size;
    const auto rows = (row_.depth + chunk_size - 1) / chunk_size;
    for (std::size_t index = 0; index < row_.chunks.size(); ++index) {
        const auto key = row_.chunks[index].key;
        const bool outside_x = key.x < 0 || key.x >= columns;
        if (outside_x || key.z < 0 || key.z >= rows)
            reject(item(reason::foliage_chunk_out_of_domain, "ChunkDigests", index, outside_x ? "Key.X" : "Key.Z")
                       .foliage_chunk_x(key.x)
                       .foliage_chunk_z(key.z)
                       .width(row_.width)
                       .depth(row_.depth)
                       .actual_integer(outside_x ? key.x : key.z)
                       .minimum_integer(0)
                       .maximum_integer((outside_x ? columns : rows) - 1));
    }
}

} // namespace

void validate_stored_layers(const block& value) {
    std::set<std::string_view> ids;
    for (std::size_t index = 0; index < value.layers.size(); ++index) {
        const auto& row = value.layers[index];
        const auto identity = [&](reason code) {
            return refusal(code)
                .layer_id(row.id)
                .index(static_cast<std::int32_t>(index))
                .field_path(std::string_view(item_path("Layers", index, "Id")));
        };
        if (row.id.empty())
            reject(identity(reason::schema_value_required));
        if (!ids.insert(row.id).second)
            reject(identity(reason::identity_duplicate).subject_kind("foliage layer"));
        layer_validation(row).check();
    }
}

} // namespace khaoz::worlddata::map::foliage
