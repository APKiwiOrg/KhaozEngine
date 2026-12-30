#include "handover.hpp"

#include "abi/worldstore_document.hpp"
#include "catalog_rows.hpp"
#include "layer_list.hpp"
#include "manifest_rows.hpp"
#include "region_source.hpp"
#include "region_strays.hpp"
#include "resident_order.hpp"

#include <algorithm>
#include <bit>
#include <utility>

namespace khaoz::worlddata::tiles {

khaoz_tiles_publication_info publication_of(const version& snapshot, std::uint64_t lineage) {
    const auto binding = binding_of(snapshot);
    const auto* state = admission_of(snapshot);
    const auto selection = state && state->from_files
                               ? state->selection
                               : static_cast<std::uint32_t>(binding ? KHAOZ_TILES_COMPLETE : KHAOZ_TILES_NONE);
    return {lineage, snapshot.generation(), binding, selection, 0};
}

namespace {

constexpr auto edit = change_cause::edit;
using legacy_order = std::vector<region_coord>;

khaoz_status refuse(refusal_detail& out, khaoz_tiles_admission_reason reason) {
    out.admission_reason = reason;
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

template <layer_element T>
bool same_layer(const std::optional<layer<T>>& first, const std::optional<layer<T>>& next) noexcept {
    return (first ? first->data() : nullptr) == (next ? next->data() : nullptr);
}

bool same_blocks(const region_block* first, const region_block& next) noexcept {
    if (!first || first->planes.size() != next.planes.size() || !first->objects.is_same(next.objects) ||
        !first->markers.is_same(next.markers))
        return false;
    for (std::size_t i = 0; i < next.planes.size(); ++i) {
        bool equal = true;
        each_layer([&](layer_row, auto member) {
            equal = equal && same_layer(first->planes[i].*member, next.planes[i].*member);
        });
        if (!equal)
            return false;
    }
    return true;
}

bool same_float(float first, float next) noexcept {
    return std::bit_cast<std::uint32_t>(first) == std::bit_cast<std::uint32_t>(next);
}

void stage_geometry(document& owner, const version& base, const manifest& header) {
    const auto* old = tile_part<manifest>(base, geometry_kind);
    if (old && old->plane_count == header.plane_count && same_float(old->tile_size, header.tile_size) &&
        same_float(old->plane_height, header.plane_height))
        return;
    auto& geometry = owner.draft<tile_block<manifest>>(tile_key(geometry_kind), edit).value;
    geometry.plane_count = header.plane_count;
    geometry.tile_size = header.tile_size;
    geometry.plane_height = header.plane_height;
}

change_cause index_cause(const std::vector<region_change>& regions) noexcept {
    return regions.empty() || std::ranges::any_of(regions, [](const auto& row) { return row.cause == edit; })
               ? edit
               : change_cause::residency;
}

void stage_header(document& owner, const version& base, world_changes& changes) {
    const auto* old = tile_part<manifest>(base, manifest_kind);
    if (!changes.header && !changes.index)
        return;
    if (changes.header)
        stage_geometry(owner, base, *changes.header);
    const bool identity_changed = !old || (changes.header && !same_manifest_identity(*old, *changes.header));
    const bool index_changed = changes.index && (!old || old->markers != changes.index->markers);
    if (!identity_changed && !index_changed)
        return;
    auto& header = owner
                       .draft<tile_block<manifest>>(tile_key(manifest_kind),
                                                    identity_changed ? edit : index_cause(changes.regions))
                       .value;
    if (identity_changed && changes.header) {
        auto& incoming = *changes.header;
        header.format_version = incoming.format_version;
        header.id = std::move(incoming.id);
        header.display_name = std::move(incoming.display_name);
        header.next_object_id = incoming.next_object_id;
        header.catalog_paths = std::move(incoming.catalog_paths);
    }
    if (index_changed) {
        header.markers = std::move(changes.index->markers);
        header.marker_index = std::move(changes.index->places);
    }
}

void stage_part(document& owner, const version& base, tile_kind kind, manifest& next, block_action action) {
    const auto* old = tile_part<manifest>(base, kind);
    if (action == block_action::clear) {
        if (old)
            owner.remove(tile_key(kind), edit);
    } else if (!old || encode_manifest_rows(*old) != encode_manifest_rows(next)) {
        owner.draft<tile_block<manifest>>(tile_key(kind), edit).value = std::move(next);
    }
}

void stage_catalog(document& owner, const version& base, world_changes& changes) {
    const auto key = tile_key(catalog_kind);
    const auto* old = catalog(base);
    if (changes.catalog_action == block_action::clear && old)
        owner.remove(key, edit);
    if (changes.catalogs && (!old || encode_catalog_rows(old->rows()) != encode_catalog_rows(changes.catalogs->rows())))
        owner.draft<catalog_block>(key, edit) = std::move(*changes.catalogs);
}

void stage_source(document& owner, const version& base, region_change& change) {
    const auto key = tile_key(source_kind, change.coord);
    const auto* old = tile_part<source_hash>(base, source_kind, change.coord);
    if (change.state == KHAOZ_TILES_REGION_KNOWN) {
        if (!old || !same_text(text_ref(old->text), text_ref(change.hash)))
            owner.draft<tile_block<source_hash>>(key, change.cause).value = {std::move(change.hash), false};
    } else if (old) {
        owner.remove(key, change.cause);
    }
}

void stage_legacy_order(document& owner, const legacy_order& old, const std::set<block_key>& departing,
                        const legacy_order& arriving, change_cause cause) {
    legacy_order next;
    next.reserve(old.size() + arriving.size());
    for (const auto coord : old)
        if (!departing.contains(tile_key(region_kind, coord)))
            next.push_back(coord);
    next.insert(next.end(), arriving.begin(), arriving.end());
    if (next != old)
        owner.draft<tile_block<legacy_order>>(tile_key(order_kind), cause).value = std::move(next);
}

bool same_tail(const resident_order& order, const std::set<block_key>& departing, const legacy_order& arriving) {
    if (departing.size() != arriving.size() || arriving.size() > order.size())
        return false;
    auto index = order.size() - arriving.size();
    return std::ranges::all_of(arriving, [&](region_coord coord) { return order.at(index++) == coord; });
}

void stage_order(document& owner, const version& base, const std::vector<region_change>& changes) {
    auto cause = change_cause::residency;
    std::set<block_key> departing;
    legacy_order arriving;
    for (const auto& change : changes) {
        const bool leaves_place = (change.arrived || !change.body) && find_region(base, change.coord);
        if (leaves_place)
            departing.insert(tile_key(region_kind, change.coord));
        if (change.arrived)
            arriving.push_back(change.coord);
        if ((leaves_place || change.arrived) && change.cause == edit)
            cause = edit;
    }
    if (const auto* legacy = tile_part<legacy_order>(base, order_kind)) {
        if (!departing.empty() || !arriving.empty())
            stage_legacy_order(owner, *legacy, departing, arriving, cause);
        return;
    }
    if (const auto* old = tile_part<resident_order>(base, order_kind); old && same_tail(*old, departing, arriving))
        return;
    auto& next = owner.draft<tile_block<resident_order>>(tile_key(order_kind), cause).value;
    for (const auto key : departing)
        next.erase({key.x, key.z});
    const auto generation = owner.next_generation();
    uint32_t rank = 0;
    for (const auto coord : arriving)
        next.append(coord, generation, rank++);
}

std::uint32_t candidates_of(const version& base, const region_block* old, block_key key, const region_block& next) {
    if (old && old->planes.size() == next.planes.size() && old->objects.is_same(next.objects))
        return base.candidates(key);
    return handover_candidates(next);
}

void stage_regions(document& owner, const version& base, std::vector<region_change>& changes) {
    std::vector<stray_region_change> replacements;
    replacements.reserve(changes.size());
    for (auto& change : changes) {
        stage_source(owner, base, change);
        const auto key = tile_key(region_kind, change.coord);
        const auto* old = find_region(base, change.coord);
        if (change.body && !same_blocks(old, *change.body)) {
            auto& replacement = owner.draft<region_block>(key, change.cause);
            replacement = std::move(*change.body);
            owner.set_draft_candidates(key, candidates_of(base, old, key, replacement));
            replacements.push_back({change.coord, &replacement, change.cause});
        } else if (!change.body && old) {
            owner.remove(key, change.cause);
            replacements.push_back({change.coord, nullptr, change.cause});
        }
    }
    if (const auto next = stage_strays(base, replacements)) {
        const auto key = tile_key(strays_kind);
        if (next->present)
            owner.draft<tile_block<stray_objects>>(key, next->cause);
        else
            owner.remove(key, next->cause);
    }
}

constexpr auto checked_facts =
    version_fact::complete | version_fact::consistent | version_fact::readable | version_fact::checked_rows;

void carry_facts(const version& base, const version& next) {
    const auto* previous = tile_part<manifest>(base, geometry_kind);
    const auto* geometry = tile_part<manifest>(next, geometry_kind);
    if (!previous || !geometry)
        return;
    const bool same_tiles = same_float(previous->tile_size, geometry->tile_size);
    const bool same_catalog = catalog(base) == catalog(next);
    const bool same_foliage = base.find(tile_key(foliage_kind)) == next.find(tile_key(foliage_kind));
    const auto carry = [&](uint32_t fact) {
        if (base.remembers(fact))
            next.remember(fact);
    };
    if (same_tiles && same_catalog) {
        carry(version_fact::compact);
        carry(version_fact::wide);
        if (same_foliage) {
            carry(version_fact::cover_compact);
            carry(version_fact::cover_wide);
        }
    }
    if (same_foliage && previous->plane_count == geometry->plane_count)
        carry(version_fact::foliage_sound);
}

} // namespace

khaoz_status prepare_world(document& owner, std::uint64_t lineage, const khaoz_tiles_handover& input,
                           khaoz_tiles_publication_info& info, khaoz_worldstore_lease_info& lease,
                           refusal_detail& refusal) {
    const auto base = owner.lease_newest();
    const auto generation = base->generation();
    // A reader may have found the rows of another writer consistent, but the next change can still break them.
    const bool checked = !owner.has_drafts() && (generation == 0 || base->remembers(version_fact::checked_rows));
    const auto* state = admission_of(*base);
    if ((state && state->family != family::tiles) || (!state && generation != 0))
        return refuse(refusal, KHAOZ_TILES_WRONG_FAMILY);
    if (input.base != generation || (state && state->from_files)) {
        info = publication_of(*base, lineage);
        return refuse(refusal, KHAOZ_TILES_STALE_BASE);
    }
    if ((state && (state->lineage != lineage || input.lineage != lineage)) || (!state && input.lineage != 0))
        return refuse(refusal, KHAOZ_TILES_WRONG_LINEAGE);

    world_changes changes;
    if (const auto status = read_handover(*base, input, changes, refusal); status != KHAOZ_OK)
        return status;
    try {
        stage_header(owner, *base, changes);
        if (changes.foliage)
            stage_part(owner, *base, foliage_kind, *changes.foliage, changes.foliage->foliage_action);
        if (changes.clearance)
            stage_part(owner, *base, clearance_kind, *changes.clearance, changes.clearance->clearance_action);
        stage_catalog(owner, *base, changes);
        stage_order(owner, *base, changes.regions);
        stage_regions(owner, *base, changes.regions);
        if (!state) {
            auto& next = owner.draft<admission_block>(tile_key(admission_kind), edit).value;
            next.lineage = lineage;
        }
        if (const auto status = prepare_leased_version(owner, lineage, lease); status != KHAOZ_OK) {
            owner.discard_drafts();
            return status;
        }
    } catch (...) {
        owner.discard_drafts();
        throw;
    }
    const auto next = owner.lease_newest();
    if (checked)
        next->remember(checked_facts);
    carry_facts(*base, *next);
    info = publication_of(*next, lineage);
    return KHAOZ_OK;
}

} // namespace khaoz::worlddata::tiles
