#include "manifest.hpp"

#include "../common/base64.hpp"
#include "../json/json_reader.hpp"
#include "abi/utf8.hpp"
#include "common/fp_scope.hpp"

#include <algorithm>
#include <charconv>
#include <exception>
#include <iterator>
#include <string_view>
#include <system_error>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

using json::node;
using json::value_kind;

struct binding_error final : std::exception {
    explicit binding_error(std::string_view field_path) : path(field_path) {}

    std::string path;
};

class dto_value {
  public:
    dto_value(const fp::FpScope& scope, node value, std::string path)
        : scope_(scope), value_(value), path_(std::move(path)) {}

    void read(nullable_manifest_text& result) const {
        if (value_.kind() == value_kind::null) {
            result.reset();
        } else {
            require(value_kind::string);
            result.emplace(std::string(value_.string()));
        }
    }

    template <typename Integer> void read(Integer& result) const {
        require(value_kind::number);
        const auto text = value_.number_text();
        const auto [end, error] = std::from_chars(text.data(), text.data() + text.size(), result);
        if (error != std::errc{} || end != text.data() + text.size())
            throw binding_error{path_};
    }

    void read(float& result) const {
        require(value_kind::number);
        if (json::parse_number(scope_, value_.number_text(), result) != json::number_status::parsed)
            throw binding_error{path_};
    }

    template <typename Row> void read(std::optional<std::vector<std::optional<Row>>>& result) const {
        if (value_.kind() == value_kind::null) {
            result.reset();
            return;
        }
        require(value_kind::array);
        auto& rows = result.emplace();
        rows.reserve(value_.size());
        value_.for_each_element([&](std::size_t i, node item) {
            rows.emplace_back();
            if (item.kind() != value_kind::null)
                dto_value(scope_, item, path_ + '[' + std::to_string(i) + ']').read_row(rows.back());
        });
    }

    void read(manifest& result) const {
        members([&](std::string_view key, const dto_value& member) {
            if (key == "$schema")
                member.read(result.schema);
            else if (key == "formatversion")
                member.read(result.format_version);
            else if (key == "id")
                member.read(result.id);
            else if (key == "displayname")
                member.read(result.display_name);
            else if (key == "tilesize")
                member.read(result.tile_size);
            else if (key == "planecount")
                member.read(result.plane_count);
            else if (key == "planeheight")
                member.read(result.plane_height);
            else if (key == "nextobjectid")
                member.read(result.next_object_id);
            else if (key == "catalogpaths")
                member.read(result.catalog_paths);
            else if (key == "regions")
                member.read(result.regions);
            else if (key == "markers")
                member.read(result.markers);
            else if (key == "foliagelayers")
                member.read(result.foliage_layers);
            else if (key == "clearance")
                member.read_clearance(result.clearance);
        });
    }

  private:
    void require(value_kind kind) const {
        if (value_.kind() != kind)
            throw binding_error{path_};
    }

    template <typename Visit> void members(const Visit& visit) const {
        require(value_kind::object);
        value_.for_each_member([&](std::string_view name, node value) {
            visit(folded_member_name(name), dto_value(scope_, value, path_ + '.' + std::string(name)));
        });
    }

    void read_row(nullable_manifest_text& result) const { read(result); }

    void read_row(std::optional<manifest_region>& result) const {
        auto& row = result.emplace();
        members([&](std::string_view key, const dto_value& member) {
            if (key == "rx")
                member.read(row.rx);
            else if (key == "rz")
                member.read(row.rz);
            else if (key == "hash")
                member.read(row.hash);
        });
    }

    void read_row(std::optional<manifest_marker>& result) const {
        auto& row = result.emplace();
        members([&](std::string_view key, const dto_value& member) {
            if (key == "name")
                member.read(row.name);
            else if (key == "x")
                member.read(row.x);
            else if (key == "z")
                member.read(row.z);
            else if (key == "plane")
                member.read(row.plane);
            else if (key == "tags")
                member.read(row.tags);
        });
    }

    void read(bool& result) const {
        const auto flag = value_.boolean();
        if (!flag)
            throw binding_error{path_};
        result = *flag;
    }

    void read_density(std::optional<std::vector<std::byte>>& result) const {
        if (value_.kind() == value_kind::null) {
            result.reset();
            return;
        }
        require(value_kind::string);
        if (!decode_base64(value_.string(), result.emplace(), base64_mode::json_byte_array))
            throw binding_error{path_};
    }

    void read_materials(std::vector<std::uint16_t>& result) const {
        result.clear();
        if (value_.kind() == value_kind::null)
            return;
        require(value_kind::array);
        result.reserve(value_.size());
        value_.for_each_element([&](std::size_t i, node item) {
            dto_value(scope_, item, path_ + '[' + std::to_string(i) + ']').read(result.emplace_back());
        });
    }

    void read_cell(float& value) const {
        if (value_.kind() == value_kind::null)
            value = 0.1F;
        else
            read(value);
    }

    void read_tolerance(float& value) const {
        if (value_.kind() == value_kind::null)
            value = 0;
        else
            read(value);
    }

    void read_row(std::optional<manifest_foliage>& result) const {
        auto& row = result.emplace();
        members([&](std::string_view key, const dto_value& member) {
            if (key == "id")
                member.read(row.id);
            else if (key == "plane")
                member.read(row.plane);
            else if (key == "originx")
                member.read(row.origin_x);
            else if (key == "originz")
                member.read(row.origin_z);
            else if (key == "cellsize")
                member.read(row.cell_size);
            else if (key == "width")
                member.read(row.width);
            else if (key == "height")
                member.read(row.height);
            else if (key == "density")
                member.read_density(row.density);
            else if (key == "seed")
                member.read(row.seed);
            else if (key == "spacing")
                member.read(row.spacing);
            else if (key == "scalemin")
                member.read(row.scale_min);
            else if (key == "scalemax")
                member.read(row.scale_max);
            else if (key == "rootoffset")
                member.read(row.root_offset);
            else if (key == "archetypes")
                member.read(row.archetypes);
            else if (key == "allowedunderlays")
                member.read_materials(row.allowed_underlays);
            else if (key == "excludeindoors")
                member.read(row.exclude_indoors);
            else if (key == "excludesolidobjects")
                member.read(row.exclude_solid_objects);
            else if (key == "doorclearance")
                member.read(row.door_clearance);
            else if (key == "edgefade")
                member.read(row.edge_fade);
        });
    }

    void read_row(std::optional<foliage_archetype>& result) const {
        auto& row = result.emplace();
        members([&](std::string_view key, const dto_value& member) {
            if (key == "id")
                member.read(row.id);
            else if (key == "weight")
                member.read(row.weight);
        });
    }

    void read_row(std::optional<clearance_rule>& result) const {
        auto& row = result.emplace();
        members([&](std::string_view key, const dto_value& member) {
            if (key == "name")
                member.read(row.name);
            else if (key == "subjecttags")
                member.read(row.subject_tags);
            else if (key == "obstacletags")
                member.read(row.obstacle_tags);
            else if (key == "tolerance")
                member.read_tolerance(row.tolerance);
        });
    }

    void read_clearance(std::optional<manifest_clearance>& result) const {
        if (value_.kind() == value_kind::null) {
            result.reset();
            return;
        }
        auto& row = result.emplace();
        members([&](std::string_view key, const dto_value& member) {
            if (key == "meshroot")
                member.read(row.mesh_root);
            else if (key == "cellsize")
                member.read_cell(row.cell_size);
            else if (key == "waivertag")
                member.read(row.waiver_tag);
            else if (key == "rules")
                member.read(row.rules);
        });
    }

    const fp::FpScope& scope_;
    node value_;
    std::string path_;
};

} // namespace

std::string_view trim_file_text(std::string_view text) {
    constexpr std::string_view extra_spaces[] = {
        "\xc2\x85",     "\xc2\xa0",     "\xe1\x9a\x80", "\xe2\x80\x80", "\xe2\x80\x81", "\xe2\x80\x82", "\xe2\x80\x83",
        "\xe2\x80\x84", "\xe2\x80\x85", "\xe2\x80\x86", "\xe2\x80\x87", "\xe2\x80\x88", "\xe2\x80\x89", "\xe2\x80\x8a",
        "\xe2\x80\xa8", "\xe2\x80\xa9", "\xe2\x80\xaf", "\xe2\x81\x9f", "\xe3\x80\x80",
    };
    constexpr std::string_view ascii = " \t\n\v\f\r";
    while (!text.empty()) {
        if (ascii.find(text.front()) != std::string_view::npos) {
            text.remove_prefix(1);
            continue;
        }
        const auto space =
            std::ranges::find_if(extra_spaces, [&](std::string_view candidate) { return text.starts_with(candidate); });
        if (space == std::end(extra_spaces))
            break;
        text.remove_prefix(space->size());
    }
    while (!text.empty()) {
        if (ascii.find(text.back()) != std::string_view::npos) {
            text.remove_suffix(1);
            continue;
        }
        const auto space =
            std::ranges::find_if(extra_spaces, [&](std::string_view candidate) { return text.ends_with(candidate); });
        if (space == std::end(extra_spaces))
            break;
        text.remove_suffix(space->size());
    }
    return text;
}

bool manifest_blank(std::string_view text) { return trim_file_text(text).empty(); }

std::optional<std::u16string> ordinal_key(const manifest_text& name) {
    if (const auto* raw = std::get_if<std::u16string>(&name))
        return *raw;

    std::string_view bytes = file_text(name);
    if (!abi::valid_utf8(bytes))
        return std::nullopt;

    std::u16string key;
    key.reserve(bytes.size());
    while (!bytes.empty()) {
        const auto lead = static_cast<unsigned char>(bytes.front());
        const auto width = lead < 0x80U ? 1U : lead < 0xe0U ? 2U : lead < 0xf0U ? 3U : 4U;
        unsigned scalar = width == 1 ? lead : lead & (0x7fU >> width);
        for (unsigned i = 1; i < width; ++i)
            scalar = (scalar << 6U) | (static_cast<unsigned char>(bytes[i]) & 0x3fU);
        bytes.remove_prefix(width);
        if (scalar <= 0xffffU) {
            key.push_back(static_cast<char16_t>(scalar));
        } else {
            const auto pair = scalar - 0x10000U;
            key.push_back(static_cast<char16_t>(0xd800U + (pair >> 10U)));
            key.push_back(static_cast<char16_t>(0xdc00U + (pair & 0x3ffU)));
        }
    }
    return key;
}

namespace {

bool validate_header(const manifest& decoded, manifest_input input, refusal_detail& refusal) {
    if (decoded.plane_count < 1) {
        refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_PLANE_COUNT_INVALID, "planeCount");
        refusal.plane_count = decoded.plane_count;
    } else if (!(decoded.tile_size > 0.0F)) {
        refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_TILE_SIZE_INVALID, "tileSize");
        refusal.tile_size = decoded.tile_size;
    } else if (!decoded.id || manifest_blank(file_text(*decoded.id))) {
        refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_ID_MISSING, "id");
    }
    return !refusal.reason;
}

} // namespace

khaoz_status parse_manifest_header(const fp::FpScope& scope, manifest_input input, manifest& result,
                                   refusal_detail& refusal) {
    result = {};
    refusal = {};
    if (!is_manifest_file_input(input.tag))
        return KHAOZ_ERROR_INVALID_ARGUMENT;

    khaoz_status status = KHAOZ_ERROR_INVALID_ARGUMENT;
    try {
        const bool parsed = json::reader::read(input.utf8, [&](const fp::FpScope&, node root) {
            if (!admit_manifest_root(input, root, refusal))
                return;
            // JsonSerializer.ReadFromNode writes the whole admitted document before converting DTO members.
            if (root.document_has_invalid_text())
                throw json::invalid_text{};
            manifest decoded;
            dto_value(scope, root, "$").read(decoded);
            if (validate_header(decoded, input, refusal)) {
                decoded.source_name = std::string(input.source_name);
                result = std::move(decoded);
                status = KHAOZ_OK;
            }
        });
        if (!parsed)
            refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_JSON_MALFORMED);
    } catch (const json::invalid_text&) {
        refusal.untyped = refusal_detail::untyped_failure::unicode_decode;
    } catch (const binding_error& error) {
        refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_JSON_MALFORMED, error.path);
    }
    if (refusal.reason == KHAOZ_TILES_REASON_MANIFEST_JSON_MALFORMED)
        refusal.cause = manifest_cause::json;
    return status;
}

const manifest_entry* manifest::find_region(std::int32_t rx, std::int32_t rz) const {
    const auto found = known.find({rx, rz});
    if (found == known.end() || !regions)
        return nullptr;
    return &required_row(regions->at(found->second));
}

std::optional<manifest_marker> manifest::find_marker(const manifest_text& name) const {
    const auto key = ordinal_key(name);
    if (!key || !markers)
        return std::nullopt;
    const auto found = marker_index.find(*key);
    return found == marker_index.end() ? std::nullopt : markers->at(found->second);
}

bool index_manifest(manifest& value, manifest_input input, refusal_detail& refusal) {
    const auto null_reference = [&]() {
        refusal.untyped = refusal_detail::untyped_failure::null_reference;
        return false;
    };
    const auto null_argument = [&](std::string_view name) {
        refusal.untyped = refusal_detail::untyped_failure::argument_null;
        refusal.field.emplace(name);
        return false;
    };
    if (!value.catalog_paths)
        return null_argument("collection");
    if (!value.regions)
        return null_reference();
    value.known.clear();
    for (const auto& region : *value.regions) {
        if (!region)
            return null_reference();
        if (!value.known.emplace(std::pair{region->rx, region->rz}, value.known.size()).second) {
            refusal.set(input, KHAOZ_TILES_REASON_MANIFEST_REGION_DUPLICATE);
            refusal.rx = region->rx;
            refusal.rz = region->rz;
            return false;
        }
    }
    if (!value.markers)
        return null_reference();
    value.marker_index.clear();
    auto& markers = *value.markers;
    for (std::size_t i = 0; i < markers.size(); ++i) {
        auto& marker = markers[i];
        if (!marker)
            return null_reference();
        if (!marker->name)
            return null_argument("key");
        auto key = ordinal_key(*marker->name);
        if (!key)
            return false;
        const auto entry = value.marker_index.try_emplace(std::move(*key), value.marker_index.size()).first;
        if (entry->second != i)
            markers[entry->second] = std::move(marker);
    }
    markers.resize(value.marker_index.size());
    return true;
}

khaoz_status parse_manifest(const fp::FpScope& scope, manifest_input input, manifest& result, refusal_detail& refusal) {
    manifest decoded;
    result = {};
    const auto status = parse_manifest_header(scope, input, decoded, refusal);
    if (status != KHAOZ_OK)
        return status;
    if (!validate_foliage(scope, decoded, input, refusal) || !validate_clearance(scope, decoded, input, refusal) ||
        !index_manifest(decoded, input, refusal))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (decoded.foliage_layers)
        decoded.foliage_action = block_action::replace;
    if (decoded.clearance)
        decoded.clearance_action = block_action::replace;
    result = std::move(decoded);
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles
