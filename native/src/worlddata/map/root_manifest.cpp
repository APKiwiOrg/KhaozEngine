#include "root_manifest.hpp"

#include "map_text.hpp"
#include "surface_page_json.hpp"
#include "surface_storage_index.hpp"
#include "typed_value.hpp"

#include "../json/json_reader.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <limits>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

// JsonValue.TryGetValue of an int32: any other value counts as absent.
std::optional<std::int32_t> int32_of(const json_value& object, std::string_view name) {
    const auto value = member_named(object, name);
    if (!value || value->kind() != json_kind::number)
        return std::nullopt;
    const auto number = whole_of(*value);
    if (!number || *number < std::numeric_limits<std::int32_t>::min() ||
        *number > std::numeric_limits<std::int32_t>::max())
        return std::nullopt;
    return static_cast<std::int32_t>(*number);
}

void read_tiles(const json_value& root, std::vector<root_tile>& tiles, std::string_view source_path) {
    const auto list = member_named(root, "tiles");
    if (!list || list->kind() != json_kind::array)
        return;
    list->for_each_element([&](std::size_t, const json_value& entry) {
        const auto index = static_cast<std::int32_t>(tiles.size());
        const auto path = "$.tiles[" + std::to_string(index) + ']';
        const auto error = [&](reason code, std::string_view field) {
            refusal detail(code);
            detail.field_path(field).index(index);
            if (!source_path.empty())
                detail.source_name(source_path).path(source_path);
            return detail;
        };
        if (entry.kind() != json_kind::object)
            reject(error(reason::schema_object_required, path));
        const auto x = int32_of(entry, "x");
        const auto z = int32_of(entry, "z");
        std::string hash;
        if (const auto value = member_named(entry, "hash"); value && value->kind() != json_kind::null) {
            // C# fails on a hash that is no text with an error of its own.
            if (value->kind() != json_kind::string)
                refuse_unreadable();
            hash = readable_text(value->string());
        }
        if (!x || !z || hash.empty()) {
            const std::string_view member = !x ? ".x" : !z ? ".z" : ".hash";
            reject(error(reason::schema_value_required, path + std::string(member)));
        }
        tiles.push_back({*x, *z, std::move(hash)});
    });
}

// The rectangle of a directory reference as the serializer reads it into MapSlotRect.
surface_slot_rect read_covers(const json_value& covers) {
    const auto slot = [&](std::string_view name) {
        const auto value = member_named(covers, name);
        const auto number = value && value->kind() == json_kind::number ? whole_of(*value) : std::nullopt;
        if (!number)
            refuse_unreadable();
        return *number;
    };
    return {slot("minX"), slot("minZ"), slot("maxXExclusive"), slot("maxZExclusive")};
}

std::size_t count_of(const json_value& object) {
    std::size_t count = 0;
    object.for_each_member([&](const raw_text&, const json_value&) { ++count; });
    return count;
}

directory_page_ref read_reference(const json_value& item, std::int32_t index) {
    const auto path = "surfaceStorage[" + std::to_string(index) + ']';
    const auto refused = [&](reason code, std::string_view member) {
        return refusal(code).field_path(std::string_view(path + std::string(member))).index(index);
    };
    if (item.kind() != json_kind::object)
        reject(refused(reason::schema_object_required, ""));
    const auto present = [](const std::optional<json_value>& value) {
        return value && value->kind() != json_kind::null;
    };
    const auto length = static_cast<std::int64_t>(count_of(item));
    if (length != 3)
        reject(refused(reason::schema_array_length_mismatch, "").actual_count(length).expected_count(3));
    for (const std::string_view name : {"surfaceId", "sha256"})
        if (!present(member_named(item, name)))
            reject(refused(reason::schema_value_required, "." + std::string(name)));
    const auto covers = member_named(item, "covers");
    if (!covers || covers->kind() != json_kind::object)
        reject(refused(reason::schema_object_required, ".covers"));
    const auto corners = static_cast<std::int64_t>(count_of(*covers));
    if (corners != 4)
        reject(refused(reason::schema_array_length_mismatch, ".covers").actual_count(corners).expected_count(4));
    constexpr std::array<std::string_view, 4> names{"minX", "minZ", "maxXExclusive", "maxZExclusive"};
    for (const auto name : names)
        if (!present(member_named(*covers, name)))
            reject(refused(reason::schema_value_required, ".covers." + std::string(name)));

    const auto text = [&](std::string_view name) {
        const auto value = member_named(item, name);
        if (value->kind() != json_kind::string)
            refuse_unreadable();
        return readable_text(value->string());
    };
    directory_page_ref page{text("surfaceId"), read_covers(*covers), text("sha256")};
    if (blank(page.surface_id))
        reject(refusal(reason::schema_value_required)
                   .field_path("$.surfaceId")
                   .surface_id(std::string_view(page.surface_id)));
    if (!page.covers.valid())
        reject(refusal(reason::bounds_invalid).field_path("$.covers"));
    if (const auto digest = validate_surface_digest(page.sha256))
        reject(*digest);
    return page;
}

} // namespace

manifest_index read_manifest_index(const json_value& root, const fp::FpScope& document_fp,
                                   std::string_view source_path) {
    manifest_index index;
    index.scheme_version = int32_of(root, "schemeVersion").value_or(1);
    if (const auto size = member_named(root, "sculptCellSize"); size && size->kind() == json_kind::number)
        (void)json::parse_number(document_fp, size->number(), index.sculpt_cell_size);
    read_tiles(root, index.tiles, source_path);
    if (const auto storage = member_named(root, "surfaceStorage")) {
        if (storage->kind() != json_kind::array)
            reject(refusal(reason::schema_array_required).field_path("surfaceStorage"));
        storage->for_each_element([&](std::size_t at, const json_value& item) {
            index.directory.push_back(read_reference(item, static_cast<std::int32_t>(at)));
        });
    }
    return index;
}

void check_manifest_index(manifest_index& index, std::span<const surface_row> surfaces,
                          std::string_view source_directory, std::string_view source_path) {
    if (!(index.sculpt_cell_size > 0.0F) || std::isinf(index.sculpt_cell_size)) {
        const bool finite = std::isfinite(index.sculpt_cell_size);
        refusal detail(finite ? reason::value_outside_range : reason::value_nonfinite);
        detail.field_path("$.sculptCellSize").actual_number(static_cast<double>(index.sculpt_cell_size));
        if (!source_path.empty())
            detail.source_name(source_path).path(source_path);
        reject(detail);
    }
    std::vector<std::string_view> names;
    for (const auto& row : surfaces)
        if (row.surface && row.surface->id)
            names.emplace_back(*row.surface->id);
    const auto made = surface_storage_index::make(std::move(index.directory), names);
    if (const auto* refused = std::get_if<refusal>(&made))
        reject(*refused);

    // MapTileIndex sorts by (z, x) and then refuses the first tile that it has seen already.
    std::ranges::sort(index.tiles, {}, [](const root_tile& tile) { return std::pair(tile.z, tile.x); });
    const auto twice = std::ranges::adjacent_find(index.tiles, [](const root_tile& left, const root_tile& right) {
        return left.x == right.x && left.z == right.z;
    });
    if (twice != index.tiles.end()) {
        auto refused = refusal(reason::identity_duplicate);
        refused.tile_x(twice->x).tile_z(twice->z).subject_kind("tile index entry");
        if (!source_directory.empty())
            refused.source_name(source_directory);
        reject(refused);
    }

    index.directory = std::get<surface_storage_index>(made).directory();
}

} // namespace khaoz::worlddata::map
