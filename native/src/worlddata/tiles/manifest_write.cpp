#include "manifest_write.hpp"

#include "../common/sha256.hpp"
#include "byte_codec.hpp"
#include "marker_index.hpp"
#include "region_write.hpp"
#include "row_codec.hpp"

#include <cstddef>
#include <cstdint>
#include <map>
#include <set>
#include <span>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

constexpr std::int32_t written_format = 1;
constexpr std::string_view schema_uri = "https://khaozengine.dev/schemas/tileworld.world.schema.json";

/// The hashes by Z and then X, the order of the file.
using region_hashes = std::map<std::pair<std::int32_t, std::int32_t>, nullable_manifest_text>;

std::string hash_of_file(const std::string& text) { return digest_hex(sha256(std::as_bytes(std::span(text)))); }

region_hashes complete_hashes(const version& snapshot, const std::vector<manifest_region>& given,
                              refusal_detail& error) {
    const auto& state = require_covered(snapshot, KHAOZ_TILES_RESIDENTS, error);
    region_hashes hashes;
    for (const auto& row : given) {
        const auto known = state.regions.find(tile_key(region_kind, {row.rx, row.rz}));
        const bool listed = known != state.regions.end() && (known->second.membership == KHAOZ_TILES_RESIDENT ||
                                                             known->second.membership == KHAOZ_TILES_UNLOADED);
        if (!listed || !hashes.emplace(std::pair(row.rz, row.rx), row.hash).second)
            throw invalid_manifest_row{};
    }
    const auto* order = tile_part<std::vector<region_coord>>(snapshot, order_kind);
    if (!order) {
        error.admission_reason = KHAOZ_TILES_INCOMPLETE_SCOPE;
        throw write_refused{};
    }
    for (const auto region : *order) {
        const std::pair place(region.rz, region.rx);
        if (hashes.contains(place))
            check_region_write(snapshot, region, error);
        else
            hashes.emplace(place, hash_of_file(write_region_file(snapshot, region, error)));
    }
    for (const auto& [key, row] : state.regions)
        if (row.membership != KHAOZ_TILES_ABSENT && !hashes.contains({key.z, key.x})) {
            name_region(error, {key.x, key.z});
            refuse_write(error, KHAOZ_TILES_WRITE_REGION_HASH_MISSING);
        }
    return hashes;
}

/// The rules that a save asks of the foliage as a whole.
void check_foliage(const foliage_rows& layers, std::int32_t planes, refusal_detail& error) {
    std::set<std::u16string> ids;
    for (const auto& row : layers) {
        const auto& layer = required_row(row);
        const auto& id = required_row(layer.id);
        auto key = ordinal_key(id);
        if (!key)
            throw invalid_manifest_row{};
        const bool fresh = ids.insert(std::move(*key)).second;
        if (fresh && static_cast<std::uint32_t>(layer.plane) < static_cast<std::uint32_t>(planes))
            continue;
        error.layer_id = spelled_text(id);
        if (!fresh)
            refuse_write(error, KHAOZ_TILES_REASON_FOLIAGE_LAYER_DUPLICATE);
        error.plane = layer.plane;
        error.plane_count = planes;
        refuse_write(error, KHAOZ_TILES_REASON_FOLIAGE_PLANE_OUTSIDE_WORLD);
    }
}

std::string indexed(std::string_view list, std::size_t index) {
    return std::string(list) + '[' + std::to_string(index) + ']';
}

void write_foliage(json::writer& out, const manifest_foliage& layer, const std::string& owner, refusal_detail& error) {
    const auto number = [&](std::string_view name, float value) { write_number(out, {owner, name}, value, error); };
    out.begin_object();
    write_member(out, "id", layer.id);
    write_member(out, "plane", layer.plane);
    number("originX", layer.origin_x);
    number("originZ", layer.origin_z);
    number("cellSize", layer.cell_size);
    write_member(out, "width", layer.width);
    write_member(out, "height", layer.height);
    out.name("density");
    out.base64_value(required_row(layer.density));
    write_member(out, "seed", layer.seed);
    number("spacing", layer.spacing);
    number("scaleMin", layer.scale_min);
    number("scaleMax", layer.scale_max);
    number("rootOffset", layer.root_offset);
    out.name("archetypes");
    out.begin_array();
    const auto& archetypes = required_row(layer.archetypes);
    for (std::size_t i = 0; i < archetypes.size(); ++i) {
        const auto& archetype = required_row(archetypes[i]);
        const auto place = indexed(owner + ".archetypes", i);
        out.begin_object();
        write_member(out, "id", archetype.id);
        write_number(out, {place, "weight"}, archetype.weight, error);
        out.end_object();
    }
    out.end_array();
    if (!layer.allowed_underlays.empty()) {
        out.name("allowedUnderlays");
        out.begin_array();
        for (const auto material : layer.allowed_underlays)
            out.value(std::uint32_t{material});
        out.end_array();
    }
    write_member(out, "excludeIndoors", layer.exclude_indoors);
    write_member(out, "excludeSolidObjects", layer.exclude_solid_objects);
    number("doorClearance", layer.door_clearance);
    number("edgeFade", layer.edge_fade);
    out.end_object();
}

void write_clearance(json::writer& out, const manifest_clearance& settings, refusal_detail& error) {
    out.begin_object();
    write_member(out, "meshRoot", settings.mesh_root);
    write_number(out, {"clearance", "cellSize"}, settings.cell_size, error);
    write_member(out, "waiverTag", settings.waiver_tag);
    out.name("rules");
    out.begin_array();
    const auto& rules = required_row(settings.rules);
    for (std::size_t i = 0; i < rules.size(); ++i) {
        const auto& rule = required_row(rules[i]);
        const auto place = indexed("clearance.rules", i);
        out.begin_object();
        write_member(out, "name", rule.name);
        write_member(out, "subjectTags", rule.subject_tags);
        write_member(out, "obstacleTags", rule.obstacle_tags);
        write_number(out, {place, "tolerance"}, rule.tolerance, error);
        out.end_object();
    }
    out.end_array();
    out.end_object();
}

/// The parts of a manifest as a version holds them.
struct manifest_parts {
    const manifest& header;
    const manifest& geometry;
    const foliage_rows* foliage = nullptr;
    const manifest_clearance* clearance = nullptr;
};

manifest_parts parts_of(const version& snapshot, refusal_detail& error) {
    static_cast<void>(require_covered(snapshot, KHAOZ_TILES_MANIFEST, error));
    const auto* header = tile_part<manifest>(snapshot, manifest_kind);
    const auto* geometry = tile_part<manifest>(snapshot, geometry_kind);
    if (!header || !geometry)
        throw std::logic_error("A covered header has no block");
    manifest_parts parts{*header, *geometry};
    if (const auto* foliage = tile_part<manifest>(snapshot, foliage_kind); foliage && foliage->foliage_layers)
        parts.foliage = &*foliage->foliage_layers;
    if (const auto* clearance = tile_part<manifest>(snapshot, clearance_kind); clearance && clearance->clearance)
        parts.clearance = &*clearance->clearance;
    return parts;
}

} // namespace

bool decode_save_rows(std::string_view bytes, save_rows& value) {
    try {
        row_codec::reader in(bytes);
        save_rows rows;
        const auto hashes = in.count(9);
        const auto markers = in.count(10);
        for (std::uint32_t i = 0; i < hashes; ++i) {
            if (!in.number<bool>(12))
                return false;
            rows.hashes.push_back({in.number<std::int32_t>(13), in.number<std::int32_t>(14), in.string(15)});
        }
        for (std::uint32_t i = 0; i < markers; ++i) {
            if (in.number<bool>(16))
                rows.markers.emplace_back(manifest_marker{in.string(17), in.number<std::int32_t>(18),
                                                          in.number<std::int32_t>(19), in.number<std::int32_t>(20),
                                                          in.tags(21)});
            else
                rows.markers.emplace_back();
        }
        if (!in.done())
            return false;
        value = std::move(rows);
        return true;
    } catch (const invalid_manifest_row&) {
        return false;
    }
}

std::string write_manifest_file(const version& snapshot, const save_rows& rows, refusal_detail& error) {
    const auto parts = parts_of(snapshot, error);
    if (parts.foliage)
        check_foliage(*parts.foliage, parts.geometry.plane_count, error);
    const auto hashes = complete_hashes(snapshot, rows.hashes, error);
    const auto markers = index_markers(snapshot, rows.markers, error);
    return json::writer::write({.indented = true}, [&](json::writer& out) {
        out.begin_object();
        write_member(out, "$schema", schema_uri);
        write_member(out, "formatVersion", written_format);
        write_member(out, "id", parts.header.id);
        write_member(out, "displayName", parts.header.display_name);
        write_number(out, {{}, "tileSize"}, parts.geometry.tile_size, error);
        write_member(out, "planeCount", parts.geometry.plane_count);
        write_number(out, {{}, "planeHeight"}, parts.geometry.plane_height, error);
        write_member(out, "catalogPaths", parts.header.catalog_paths);
        write_member(out, "nextObjectId", parts.header.next_object_id);
        out.name("regions");
        out.begin_array();
        for (const auto& [place, hash] : hashes) {
            out.begin_object();
            write_member(out, "rx", place.second);
            write_member(out, "rz", place.first);
            write_member(out, "hash", hash);
            out.end_object();
        }
        out.end_array();
        if (parts.foliage && !parts.foliage->empty()) {
            out.name("foliageLayers");
            out.begin_array();
            for (std::size_t i = 0; i < parts.foliage->size(); ++i)
                write_foliage(out, required_row((*parts.foliage)[i]), indexed("foliageLayers", i), error);
            out.end_array();
        }
        if (parts.clearance) {
            out.name("clearance");
            write_clearance(out, *parts.clearance, error);
        }
        out.name("markers");
        out.begin_array();
        for (const auto* marker : markers) {
            out.begin_object();
            write_member(out, "name", marker->name);
            write_place(out, *marker);
            write_member(out, "tags", marker->tags);
            out.end_object();
        }
        out.end_array();
        out.end_object();
    });
}

} // namespace khaoz::worlddata::tiles
