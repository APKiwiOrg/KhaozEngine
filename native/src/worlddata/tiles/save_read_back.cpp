#include "save_read_back.hpp"

#include "manifest_rows.hpp"
#include "marker_index.hpp"
#include "region_write.hpp"

#include <algorithm>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

void spell(nullable_manifest_text& value) {
    if (value)
        value = manifest_text(spelled_text(*value));
}

void spell(std::optional<manifest_text_rows>& values) {
    if (values)
        for (auto& value : *values)
            spell(value);
}

std::optional<manifest_text_rows> spell_tags(tags_ref tags) {
    if (!tags)
        return {};
    manifest_text_rows spelled;
    spelled.reserve(tags.size());
    for (const auto text : tags.texts())
        spelled.push_back(text ? nullable_manifest_text(spelled_text(text)) : std::nullopt);
    return spelled;
}

void normalize_foliage(manifest& expected, const manifest* part) {
    if (!part || !part->foliage_layers || part->foliage_layers->empty())
        return;
    expected.foliage_action = block_action::replace;
    auto& layers = expected.foliage_layers.emplace(*part->foliage_layers);
    for (auto& layer : layers) {
        if (!layer || !layer->archetypes)
            throw invalid_manifest_row{};
        spell(layer->id);
        for (auto& item : *layer->archetypes) {
            if (!item)
                throw invalid_manifest_row{};
            spell(item->id);
        }
    }
}

void normalize_clearance(manifest& expected, const manifest* part) {
    if (!part || !part->clearance)
        return;
    expected.clearance_action = block_action::replace;
    auto& clearance = expected.clearance.emplace(*part->clearance);
    if (!clearance.mesh_root)
        clearance.mesh_root = std::string{};
    spell(clearance.mesh_root);
    spell(clearance.waiver_tag);
    if (!clearance.rules)
        throw invalid_manifest_row{};
    for (auto& rule : *clearance.rules) {
        if (!rule)
            throw invalid_manifest_row{};
        if (!rule->name)
            rule->name = std::string{};
        if (!rule->subject_tags)
            rule->subject_tags.emplace();
        if (!rule->obstacle_tags)
            rule->obstacle_tags.emplace();
        spell(rule->name);
        spell(rule->subject_tags);
        spell(rule->obstacle_tags);
    }
}

} // namespace

bool matches_manifest_read_back(const version& snapshot, const save_rows& rows, const manifest& saved) {
    const auto& header = *tile_part<manifest>(snapshot, manifest_kind);
    const auto& geometry = *tile_part<manifest>(snapshot, geometry_kind);
    manifest expected;
    expected.source_name = saved.source_name;
    expected.schema = std::string("https://khaozengine.dev/schemas/tileworld.world.schema.json");
    expected.format_version = 1;
    expected.id = header.id;
    if (header.display_name)
        expected.display_name = header.display_name;
    if (header.catalog_paths)
        expected.catalog_paths = header.catalog_paths;
    expected.tile_size = geometry.tile_size;
    expected.plane_count = geometry.plane_count;
    expected.plane_height = geometry.plane_height;
    expected.next_object_id = header.next_object_id;
    spell(expected.id);
    spell(expected.display_name);
    spell(expected.catalog_paths);
    normalize_foliage(expected, tile_part<manifest>(snapshot, foliage_kind));
    normalize_clearance(expected, tile_part<manifest>(snapshot, clearance_kind));

    auto& regions = expected.regions.emplace();
    for (auto row : rows.hashes) {
        spell(row.hash);
        regions.emplace_back(std::move(row));
    }
    std::ranges::sort(regions, {}, [](const auto& row) {
        const auto& selected = required_row(row);
        return std::pair(selected.rz, selected.rx);
    });

    refusal_detail refusal;
    auto& markers = expected.markers.emplace();
    for (const auto& marker : index_markers(snapshot, rows.markers, refusal)) {
        markers.emplace_back(
            manifest_marker{spelled_text(marker.name), marker.x, marker.z, marker.plane, spell_tags(marker.tags)});
    }
    if (!index_manifest(expected, {manifest_input_tag::original, {}, {}, true}, refusal))
        return false;
    return encode_manifest_rows(expected) == encode_manifest_rows(saved);
}

std::string encode_manifest_metadata(const manifest& value) {
    auto metadata = value;
    metadata.source_name = manifest_text{};
    metadata.regions.emplace();
    return encode_manifest_rows(metadata);
}

khaoz_status check_saved_manifest(const version& snapshot, const save_rows& rows, const manifest& loaded,
                                  std::string_view source, refusal_detail& refusal) {
    if (matches_manifest_read_back(snapshot, rows, loaded))
        return KHAOZ_OK;
    refusal.set({manifest_input_tag::original, {}, source}, KHAOZ_TILES_REASON_WORLD_SAVE_READ_BACK_MISMATCH);
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

khaoz_status check_saved_region(const region_block& authored, const region_block& loaded, std::string_view source,
                                refusal_detail& refusal) {
    if (matches_region_read_back(authored, loaded))
        return KHAOZ_OK;
    refusal.set({manifest_input_tag::original, {}, source}, KHAOZ_TILES_REASON_WORLD_SAVE_READ_BACK_MISMATCH);
    name_region(refusal, authored.coord);
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

} // namespace khaoz::worlddata::tiles
