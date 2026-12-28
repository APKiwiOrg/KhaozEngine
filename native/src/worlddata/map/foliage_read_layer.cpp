#include "foliage_read.hpp"

#include <array>
#include <limits>
#include <optional>
#include <string>
#include <string_view>

namespace khaoz::worlddata::map::foliage {
namespace {

using field = layer_field;

constexpr std::array<std::string_view, 2> surface_names{"kind", "surfaceId"};
constexpr std::array<std::string_view, 5> space_names{"kind", "spaceId", "referenceY", "searchBelow", "searchAbove"};
constexpr std::array<std::string_view, 2> model_names{"assetId", "weight"};
constexpr std::array<std::string_view, 3> material_members{"id", "resourceId", "kind"};
constexpr std::array<std::string_view, 3> policy_names{"id", "version", "normalBoundaryHeight"};
constexpr std::array<std::string_view, 2> ordinal_names{"surfaceId", "ordinal"};
constexpr std::array<std::string_view, 5> rule_names{"id", "assetId", "kind", "footprint", "placementTag"};
constexpr std::array<std::string_view, 5> mask_names{"id", "owner", "support", "kind", "footprint"};
constexpr std::array<std::string_view, 2> owner_support_names{"owner", "support"};
constexpr std::array<std::string_view, 3> owner_names{"scope", "kind", "id"};
constexpr std::array<std::string_view, 4> rect_names{"minX", "minZ", "maxX", "maxZ"};

constexpr std::string_view name(field slot) { return layer_names[static_cast<std::size_t>(slot)]; }

binding read_binding(const json_value& value, const location& at, const values& read) {
    require_object(value, at);
    std::optional<json_value> kind;
    value.for_each_member([&](const raw_text& raw, const json_value& member) {
        std::string decoded;
        if (text_view(raw, decoded) == "kind")
            kind = member;
    });
    if (!kind)
        at.property("kind").reject(reason::schema_value_required);
    const auto selected = read.name<support_kind>(*kind, at.property("kind"), support_names, "MapSupportBindingKind");
    if (selected == support_kind::surface) {
        const object fields(value, at, surface_names);
        return {selected, read.text(fields[1], at.property("surfaceId"))};
    }
    const object fields(value, at, space_names);
    return {selected, read.text(fields[1], at.property("spaceId")), read.finite(fields[2], at.property("referenceY")),
            read.finite(fields[3], at.property("searchBelow")), read.finite(fields[4], at.property("searchAbove"))};
}

rect read_rect(const json_value& value, const location& at, const values& read) {
    const object fields(value, at, rect_names);
    return {read.finite(fields[0], at.property("minX")), read.finite(fields[1], at.property("minZ")),
            read.finite(fields[2], at.property("maxX")), read.finite(fields[3], at.property("maxZ"))};
}

owner_ref read_owner(const json_value& value, const location& at, const values& read) {
    const object fields(value, at, owner_names);
    return {read.name<reference_scope>(fields[0], at.property("scope"), scope_names, "MapPrefabReferenceScope"),
            read.name<child_kind>(fields[1], at.property("kind"), child_names, "MapPrefabChildKind"),
            read.text(fields[2], at.property("id"))};
}

model read_model(const json_value& value, const location& at, const values& read) {
    const object fields(value, at, model_names);
    return {read.text(fields[0], at.property("assetId")), read.finite(fields[1], at.property("weight"))};
}

material read_material(const json_value& value, const location& at, const values& read) {
    const object fields(value, at, material_members);
    return {read.material_id(fields[0], at.property("id")), read.text(fields[1], at.property("resourceId")),
            read.name<material_kind>(fields[2], at.property("kind"), material_names, "MapFoliageMaterialKind")};
}

policy read_policy(const json_value& value, const location& at, const values& read) {
    const object fields(value, at, policy_names);
    return {read.text(fields[0], at.property("id")), read.integer(fields[1], at.property("version")),
            read.finite(fields[2], at.property("normalBoundaryHeight"))};
}

compatibility_ordinal read_ordinal(const json_value& value, const location& at, const values& read) {
    const object fields(value, at, ordinal_names);
    return {read.text(fields[0], at.property("surfaceId")), read.integer(fields[1], at.property("ordinal"))};
}

rule read_rule(const json_value& value, const location& at, const values& read) {
    const object fields(value, at, rule_names, rule_names.size() - 1);
    return {read.text(fields[0], at.property("id")), read.text(fields[1], at.property("assetId")),
            fields.has(4) ? std::optional(read.text(fields[4], at.property("placementTag"))) : std::nullopt,
            read.name<clearance_kind>(fields[2], at.property("kind"), clearance_names, "MapFoliageClearanceKind"),
            read_rect(fields[3], at.property("footprint"), read)};
}

mask read_mask(const json_value& value, const location& at, const values& read) {
    const object fields(value, at, mask_names);
    return {read.text(fields[0], at.property("id")), read_owner(fields[1], at.property("owner"), read),
            read_binding(fields[2], at.property("support"), read),
            read.name<clearance_kind>(fields[3], at.property("kind"), clearance_names, "MapFoliageClearanceKind"),
            read_rect(fields[4], at.property("footprint"), read)};
}

owner_support read_owner_support(const json_value& value, const location& at, const values& read) {
    const object fields(value, at, owner_support_names);
    return {read_owner(fields[0], at.property("owner"), read), read_binding(fields[1], at.property("support"), read)};
}

} // namespace

layer_counts check_lists(const layer_object& fields, const location& at) {
    const auto size = [&](field slot, std::size_t limit) { return count_array(fields[slot], name(slot), limit, at); };
    return {size(field::models, max_models),       size(field::allowed_materials, max_materials),
            size(field::materials, max_materials), size(field::ordinals, std::numeric_limits<std::int32_t>::max()),
            size(field::rules, max_rules),         size(field::masks, max_masks),
            size(field::owners, max_owners),       size(field::chunks, max_chunks)};
}

layer read_layer(const layer_object& fields, const layer_counts& count, location at, const values& read) {
    const auto id = read.text(fields[field::id], at.property("id"));
    at.layer_id = id;
    const auto finite = [&](field slot) { return read.finite(fields[slot], at.property(name(slot))); };
    const auto integer = [&](field slot) { return read.integer(fields[slot], at.property(name(slot))); };
    const auto boolean = [&](field slot) { return read.boolean(fields[slot], at.property(name(slot))); };
    const auto rows = [&](field slot, std::size_t num, auto item) {
        return read_rows(fields[slot], num, [&](const json_value& value, std::size_t index) {
            return item(value, at.item(name(slot), index), read);
        });
    };
    return {id,
            read_binding(fields[field::support], at.property("support"), read),
            finite(field::origin_x),
            finite(field::origin_z),
            finite(field::cell_size),
            integer(field::width),
            integer(field::depth),
            read.name<row_direction>(fields[field::row_direction], at.property("rowDirection"), direction_names,
                                     "MapRowDirection"),
            integer(field::seed),
            finite(field::spacing),
            finite(field::scale_min),
            finite(field::scale_max),
            finite(field::root_offset),
            rows(field::models, count.models, read_model),
            read_rows(fields[field::allowed_materials], count.allowed_materials,
                      [&](const json_value& value, std::size_t index) {
                          return read.material_id(value, at.item("allowedVisibleMaterials", index));
                      }),
            rows(field::materials, count.materials, read_material),
            read_policy(fields[field::policy], at.property("policy"), read),
            boolean(field::exclude_indoors),
            boolean(field::exclude_solid_objects),
            finite(field::door_clearance),
            finite(field::edge_fade),
            rows(field::ordinals, count.ordinals, read_ordinal),
            rows(field::rules, count.rules, read_rule),
            rows(field::masks, count.masks, read_mask),
            rows(field::owners, count.owners, read_owner_support),
            {},
            {},
            {}};
}

} // namespace khaoz::worlddata::map::foliage
