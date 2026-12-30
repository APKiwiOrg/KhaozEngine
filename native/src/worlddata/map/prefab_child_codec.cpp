#include "prefab_child_codec.hpp"

#include "water_block.hpp"

#include <algorithm>
#include <array>
#include <type_traits>

namespace khaoz::worlddata::map::prefab_wire {
namespace {

constexpr std::array<std::string_view, 9> child_fields{"type",   "key",  "value",          "surface",   "patches",
                                                       "anchor", "name", "localTransform", "references"};
constexpr std::array<std::string_view, 2> optional{"localTransform", "references"};
constexpr std::array<std::string_view, 8> placement_required{"id", "kind", "assetId", "x", "z", "yaw", "scale", "tags"};
constexpr std::array<std::string_view, 4> placement_optional{"y", "numericId", "displayName", "supportBinding"};

struct child_shape {
    using check_type = void (*)(const json_value&, std::string_view);
    using read_type = prefab_child_value (*)(dto_reading&, const json_value&);
    std::string_view type;
    check_type check;
    read_type read;
    std::string_view primary = "value";
    std::string_view secondary;
};

template <typename Record> prefab_child_value read_payload(dto_reading& reading, const json_value& value) {
    return read_dto<Record>(reading, value, "$");
}

template <bool Body> prefab_child_value read_water_payload(dto_reading& reading, const json_value& value) {
    std::string bytes(Body ? R"({"media":[],"bodies":[)" : R"({"bodies":[],"media":[)");
    form_writer writer(reading.scope, bytes, member_order::written);
    writer.copy(value);
    bytes += "]}";
    auto water = read_water(json_value::document(bytes), "$");
    if constexpr (Body)
        return prefab_water_child{std::move(water)};
    return prefab_medium_child{std::move(water)};
}

template <typename T> constexpr child_shape::check_type check_payload = &require_dto<T>;
template <typename T> constexpr child_shape::read_type read_member = &read_payload<T>;
constexpr std::array shapes{
    child_shape{"Placement", check_payload<prefab_placement>, read_member<prefab_placement>, "value", {}},
    child_shape{"Surface", check_payload<prefab_surface>, nullptr, "surface", "patches"},
    child_shape{"Record", nullptr, nullptr, "value", "anchor"},
    child_shape{"Storey", nullptr, nullptr, "name", {}},
    child_shape{"WaterMedium", nullptr, &read_water_payload<false>, "value", {}},
    child_shape{"WaterBody", nullptr, &read_water_payload<true>, "value", {}},
    child_shape{"Light", check_payload<prefab_light>, read_member<prefab_light>, "value", {}},
    child_shape{"Marker", check_payload<prefab_marker>, read_member<prefab_marker>, "value", {}},
    child_shape{"RoofLink", check_payload<prefab_roof_link>, read_member<prefab_roof_link>, "value", {}},
    child_shape{"RoofGroup", check_payload<prefab_roof_group>, read_member<prefab_roof_group>, "value", {}},
};

constexpr auto kinds = [] {
    std::array<std::string_view, shapes.size()> types{};
    std::ranges::transform(shapes, types.begin(), &child_shape::type);
    return types;
}();

const child_shape& shape_of(std::string_view type) {
    static constexpr child_shape unknown{"", nullptr, nullptr, "value", {}};
    const auto found = std::ranges::find(shapes, type, &child_shape::type);
    return found == shapes.end() ? unknown : *found;
}

void check_placement(const json_value& value) {
    check_custom_members(value, placement_required, placement_optional, "$.value");
    constexpr std::array<std::string_view, 1> numeric{"numericId"};
    const object_fields fields(value, numeric);
    if (fields.has(0) && fields[0].kind() != json_kind::null)
        reject(refusal(reason::authored_ownership_mismatch).child_kind("Placement").field_path("$.value.numericId"));
}

prefab_child_value read_child_value(const child_shape& shape, const object_fields<child_fields.size()>& fields,
                                    dto_reading& reading, const prefab_child_key& key, std::string_view path) {
    if (shape.read != nullptr)
        return shape.read(reading, fields[fields.find(shape.primary)]);
    if (shape.type == "Surface") {
        auto surface = read_dto<prefab_surface>(reading, fields[3], "$");
        require_paint_priority(surface);
        return prefab_surface_child{std::move(surface), read_dto<std::vector<surface_patch>>(reading, fields[4], "$")};
    }
    if (shape.type == "Record")
        return prefab_record_child{read_prefab_record(reading, fields[2]),
                                   read_dto<patch_key_view>(reading, fields[5], "$")};
    if (shape.type == "Storey") {
        if (fields[6].kind() != json_kind::string)
            refuse_value(path);
        return reading.strings.intern(readable_text(fields[6].string()));
    }
    refuse_operation(readable_text(fields[0].string()), key);
}

void write_child_value(form_writer& out, std::vector<form_writer::member>& members, const prefab_child_value& payload) {
    std::visit(
        [&]<typename T>(const T& value) {
            if constexpr (std::is_same_v<T, prefab_surface_child>) {
                members.push_back({"surface", [&out, &value] { write_dto(out, value.surface); }});
                members.push_back({"patches", [&out, &value] { write_prefab_patches(out, value.patches); }});
            } else if constexpr (std::is_same_v<T, prefab_record_child>) {
                members.push_back({"value", [&out, &value] { write_prefab_record(out, value.envelope); }});
                members.push_back({"anchor", [&out, &value] { write_dto(out, value.anchor); }});
            } else if constexpr (std::is_same_v<T, std::string_view>) {
                members.push_back({"name", [&out, &value] { out.text(value); }});
            } else if constexpr (std::is_same_v<T, prefab_water_child>) {
                const auto* block = static_cast<const water_block*>(value.water.get());
                members.push_back({"value", [&out, block] { write_water_body(out, block->bodies().front()); }});
            } else if constexpr (std::is_same_v<T, prefab_medium_child>) {
                const auto* block = static_cast<const water_block*>(value.water.get());
                members.push_back({"value", [&out, block] { write_water_medium(out, block->media().front()); }});
            } else {
                members.push_back({"value", [&out, &value] { write_dto(out, value); }});
            }
        },
        payload);
}

} // namespace

std::string_view child_kind(const json_value& value, std::string_view path) {
    return exact_enum(value, kinds, "MapPrefabChildKind", path);
}

bool is_prefab_child_kind(std::string_view kind) noexcept { return std::ranges::find(kinds, kind) != kinds.end(); }

bool needs_native_roundtrip(const prefab_child& child) {
    if (child.payload_kind != child.key.kind)
        return true;
    const auto* placement = std::get_if<prefab_placement>(&child.value);
    return placement != nullptr && !placement->asset_id;
}

void check_custom_members(const json_value& value, std::span<const std::string_view> required,
                          std::span<const std::string_view> optional_members, std::string_view path) {
    if (value.kind() != json_kind::object)
        reject(refusal(reason::schema_object_required).field_path(path));
    value.for_each_member([&](const raw_text& raw, const json_value&) {
        const auto name = readable_text(raw);
        if (std::ranges::find(required, name) == required.end() &&
            std::ranges::find(optional_members, name) == optional_members.end())
            reject(refusal(reason::schema_member_unknown).field_path(std::string_view(member_path(path, name))));
    });
}

std::optional<std::string> submitted_type(const json_value& value, std::string_view path) {
    if (value.kind() != json_kind::object)
        return std::nullopt;
    constexpr std::array<std::string_view, 1> type{"type"};
    const object_fields fields(value, type);
    fields.require(0, path);
    if (fields[0].kind() != json_kind::string)
        return std::nullopt;
    return readable_text(fields[0].string());
}

void refuse_operation(std::string_view type, const prefab_child_key& child) {
    auto error =
        refusal(reason::operation_kind_unsupported).field_path("$.type").actual_text(type).child_key_kind(child.kind);
    if (child.key.data() != nullptr)
        error.child_key(child.key);
    reject(error);
}

void converter<prefab_child>::require(const json_value& value, std::string_view path) {
    const auto type = submitted_type(value, path);
    if (!type)
        return;
    const auto& shape = shape_of(*type);
    const object_fields fields(value, child_fields);
    fields.require(1, path);
    require_dto<prefab_child_key>(fields[1], member_path(path, "key"));
    const auto primary = fields.find(shape.primary);
    fields.require(primary, path);
    if (shape.check != nullptr)
        shape.check(fields[primary], member_path(path, shape.primary));
    if (!shape.secondary.empty())
        fields.require(fields.find(shape.secondary), path);
    if (fields.has(7))
        require_dto<prefab_transform>(fields[7], member_path(path, optional[0]));
    if (fields.has(8))
        require_dto<std::vector<prefab_reference_slot>>(fields[8], member_path(path, optional[1]));
    if (shape.type == "Placement" && fields[2].kind() == json_kind::object) {
        const object_fields placement(fields[2], placement_required);
        for (std::size_t i = 0; i < placement_required.size(); ++i)
            placement.require(i, member_path(path, "value"));
    }
}

prefab_child converter<prefab_child>::read(dto_reading& reading, const json_value& value, std::string_view path) {
    const auto type = submitted_type(value, "$");
    if (!type)
        refuse_value(path);
    const auto& shape = shape_of(*type);
    const std::array<std::string_view, 4> required{"type", "key", shape.primary, shape.secondary};
    check_custom_members(value, std::span(required).first(shape.secondary.empty() ? 3 : 4), optional, "$");
    const object_fields fields(value, child_fields);
    if (shape.type == "Placement")
        check_placement(fields[2]);
    const auto key = read_dto<prefab_child_key>(reading, fields[1], "$");
    auto payload = read_child_value(shape, fields, reading, key, path);
    constexpr prefab_transform identity{{0, 0, 0}, 0, 1};
    const auto local = fields.has(7) ? read_dto<prefab_transform>(reading, fields[7], "$") : identity;
    auto references = fields.has(8) ? read_dto<std::vector<prefab_reference_slot>>(reading, fields[8], "$")
                                    : std::vector<prefab_reference_slot>{};
    return {key, std::move(payload), local, std::move(references), shape.type};
}

void converter<prefab_child>::write(form_writer& out, const prefab_child& child) {
    std::vector<form_writer::member> members{{"type", [&] { out.text(child.key.kind); }},
                                             {"key", [&] { write_dto(out, child.key); }}};
    write_child_value(out, members, child.value);
    members.push_back({"localTransform", [&] { write_dto(out, child.local_transform); }});
    members.push_back({"references", [&] {
                           constexpr auto by_path = [](const auto& row) { return std::array{row.path}; };
                           write_dto_sorted<prefab_reference_slot, by_path>(out, child.references);
                       }});
    out.object(std::move(members));
}

} // namespace khaoz::worlddata::map::prefab_wire
