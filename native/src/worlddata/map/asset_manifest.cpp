#include "asset_manifest.hpp"

#include "asset_manifest_json.hpp"
#include "map_text.hpp"
#include "prefab_input.hpp"

#include "common/fp_scope.hpp"

#include <algorithm>
#include <cmath>
#include <limits>
#include <new>
#include <stdexcept>

namespace khaoz::worlddata::map {
namespace {

using namespace asset_wire;
using prefab_wire::object_fields;

std::optional<std::string> optional_text(const json_value& value) {
    if (value.kind() == json_kind::null)
        return std::nullopt;
    return readable_text(value.string());
}

std::optional<std::string_view> view(const std::optional<std::string>& value) noexcept {
    if (value)
        return *value;
    return std::nullopt;
}

struct manifest_subject {
    refusal_field kind;
    std::optional<std::string_view> id;

    [[noreturn]] void missing(std::string_view path) const {
        auto detail = refusal(reason::schema_value_required).field_path(path);
        if (id) {
            if (kind == refusal_field::asset_id)
                detail.asset_id(*id);
            else
                detail.resource_id(*id);
        }
        reject(detail);
    }
};

std::string descriptor_text(const json_value& value, const manifest_subject& subject, std::string_view path) {
    auto text = optional_text(value);
    if (!text || blank(*text))
        subject.missing(path);
    return std::move(*text);
}

std::vector<std::string> ids(const json_value& value, const manifest_subject& subject, std::string_view path) {
    if (value.kind() == json_kind::null)
        subject.missing(path);
    std::vector<std::string> result;
    value.for_each_element([&](std::size_t index, const json_value& item) {
        auto text = optional_text(item);
        if (!text || blank(*text))
            subject.missing(item_path(path, index));
        result.push_back(std::move(*text));
    });
    return result;
}

std::array<float, 3> components(const fp::FpScope& scope, const json_value& value) {
    const object_fields fields(value, vector_fields);
    const value_reading reading{scope, {}};
    return {binary32_of(reading, fields[0]), binary32_of(reading, fields[1]), binary32_of(reading, fields[2])};
}

asset_bounds bounds_of(const fp::FpScope& scope, const json_value& value, std::string_view id, std::string_view path) {
    const object_fields fields(value, bounds_fields);
    asset_bounds bounds{components(scope, fields[0]), components(scope, fields[1])};
    for (std::size_t axis = 0; axis < 3; ++axis)
        if (bounds.minimum[axis] > bounds.maximum[axis])
            reject(refusal(reason::bounds_invalid).asset_id(id).field_path(path));
    return bounds;
}

asset_descriptor read_descriptor(const fp::FpScope& scope, const json_value& value, std::string_view path) {
    if (value.kind() == json_kind::null)
        reject(refusal(reason::schema_value_required).field_path(path));
    const object_fields fields(value, descriptor_fields);
    const auto field = [&](std::size_t index) { return member_path(path, descriptor_fields[index]); };
    auto id = optional_text(fields[0]);
    if (!id || blank(*id))
        manifest_subject{refusal_field::asset_id, view(id)}.missing(field(0));
    asset_descriptor asset;
    asset.id = std::move(*id);
    const manifest_subject owner{refusal_field::asset_id, asset.id};
    asset.mesh_resource_id = descriptor_text(fields[1], owner, field(1));
    if (fields.has(2) && fields[2].kind() != json_kind::null)
        asset.collision_resource_id = descriptor_text(fields[2], owner, field(2));
    if (fields.has(3) && fields[3].kind() != json_kind::null)
        asset.selection_resource_id = descriptor_text(fields[3], owner, field(3));
    asset.support_resource_ids = ids(fields[4], owner, field(4));
    asset.material_resource_ids = ids(fields[5], owner, field(5));
    asset.lod_resource_ids = ids(fields[6], owner, field(6));
    asset.light_resource_ids = ids(fields[7], owner, field(7));
    asset.source = descriptor_text(fields[12], owner, field(12));
    asset.license = descriptor_text(fields[13], owner, field(13));
    asset.source_units_to_metres = binary32_of(value_reading{scope, {}}, fields[8]);
    const auto units = asset.source_units_to_metres;
    if (!std::isfinite(units))
        reject(refusal(reason::value_nonfinite)
                   .asset_id(std::string_view(asset.id))
                   .field_path(std::string_view(field(8))));
    if (units <= 0)
        reject(refusal(reason::value_outside_range)
                   .asset_id(std::string_view(asset.id))
                   .field_path(std::string_view(field(8)))
                   .actual_number(units)
                   .minimum_number(0));
    asset.render_bounds = bounds_of(scope, fields[9], asset.id, field(9));
    if (fields.has(10) && fields[10].kind() != json_kind::null)
        asset.lod_bounds = bounds_of(scope, fields[10], asset.id, field(10));
    if (fields.has(11) && fields[11].kind() != json_kind::null)
        asset.light_bounds = bounds_of(scope, fields[11], asset.id, field(11));
    if (fields.has(14))
        asset.category = optional_text(fields[14]);
    asset.textured = fields[15].boolean();
    return asset;
}

asset_reference read_reference(const json_value& value, std::string_view path) {
    if (value.kind() == json_kind::null)
        reject(refusal(reason::schema_value_required).field_path(path));
    const object_fields fields(value, reference_fields);
    auto id = optional_text(fields[0]);
    auto address = optional_text(fields[1]);
    auto hash = optional_text(fields[2]);
    const auto version = prefab_wire::integer<std::int32_t>(fields[3], path);
    if (const auto error =
            check_asset_reference(asset_reference_input{view(id), view(address), view(hash), version}, path))
        reject(*error);
    return {std::move(id).value_or(""), std::move(address).value_or(""), std::move(hash).value_or(""), version};
}

asset_resource read_resource(const json_value& value, std::string_view path) {
    const object_fields fields(value, resource_fields);
    auto reference = read_reference(fields[0], member_path(path, "reference"));
    const auto kind = parse_asset_kind(readable_text(fields[1].string())).value_or(asset_resource_kind::manifest);
    const manifest_subject owner{refusal_field::resource_id, reference.id};
    auto dependencies = ids(fields[2], owner, member_path(path, "dependencies"));
    return {std::move(reference), kind, std::move(dependencies)};
}

asset_manifest decode(std::string_view bytes, asset_entry_budget entries) {
    const fp::FpScope scope;
    json::token_reader reader(bytes, {.strict = true});
    const auto spans = [&] {
        try {
            return json_spans(reader);
        } catch (const json::read_error&) {
            reject(with_json_position(refusal(reason::schema_malformed), bytes, reader.position()));
        }
    }();
    const auto root = json_value(json::token_reader(bytes, {.strict = true}), &spans);
    reject_duplicate_members(root);
    const auto start = entries.used;
    manifest_shape(scope, bytes).check(root, entries);
    const object_fields fields(root, manifest_fields);
    if (prefab_wire::integer<std::int32_t>(fields[0], "$.payloadVersion") != 1 || fields[1].kind() == json_kind::null ||
        fields[2].kind() == json_kind::null)
        refuse_unreadable();
    fields[2].for_each_element([](std::size_t, const json_value& resource) {
        if (resource.kind() != json_kind::object)
            refuse_unreadable();
        const object_fields row(resource, resource_fields);
        if (!parse_asset_kind(readable_text(row[1].string())))
            refuse_unreadable();
    });
    asset_manifest result;
    result.entry_count = entries.used - start;
    fields[1].for_each_element([&](std::size_t index, const json_value& asset) {
        result.assets.push_back(read_descriptor(scope, asset, item_path("$.assets", index)));
    });
    fields[2].for_each_element([&](std::size_t index, const json_value& resource) {
        result.resources.push_back(read_resource(resource, item_path("$.resources", index)));
    });
    return result;
}

} // namespace

std::optional<refusal> asset_entry_budget::add(std::uint64_t count) noexcept {
    const bool overflow = count > std::numeric_limits<std::uint64_t>::max() - used;
    const auto total = overflow ? std::numeric_limits<std::uint64_t>::max() : used + count;
    if (overflow || (limit && total > *limit)) {
        const auto clamp = [](std::uint64_t amount) {
            constexpr auto maximum = std::numeric_limits<std::int64_t>::max();
            return static_cast<std::int64_t>(std::min(amount, static_cast<std::uint64_t>(maximum)));
        };
        return refusal(reason::work_capacity_exceeded)
            .budget("AssetEntries")
            .actual_count(clamp(total))
            .limit(clamp(limit.value_or(std::numeric_limits<std::uint64_t>::max())));
    }
    used = total;
    return std::nullopt;
}

asset_manifest_result read_asset_manifest(std::span<const std::byte> bytes, std::string_view id,
                                          asset_entry_budget entries) noexcept {
    try {
        // NOLINTNEXTLINE(cppcoreguidelines-pro-type-reinterpret-cast): Char views can alias byte storage.
        const std::string_view text(reinterpret_cast<const char*>(bytes.data()), bytes.size());
        return decode(text, entries);
    } catch (const refusal_error& error) {
        auto detail = error.detail;
        if (detail.reason == reason::schema_malformed || detail.has(refusal_field::line_number))
            detail.resource_id(id);
        return detail;
    } catch (const std::bad_alloc&) {
        return refusal(reason::out_of_memory);
    } catch (const std::length_error&) {
        return refusal(reason::out_of_memory);
    }
}

} // namespace khaoz::worlddata::map
