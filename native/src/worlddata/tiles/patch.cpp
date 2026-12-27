#include "patch.hpp"

#include "common/fp_scope.hpp"
#include "manifest_rows.hpp"
#include "region_draft.hpp"
#include "region_read.hpp"
#include "region_rows.hpp"
#include "region_things.hpp"
#include "shared_planes.hpp"
#include "version_facts.hpp"
#include "wire.hpp"

#include <algorithm>
#include <functional>
#include <map>
#include <set>
#include <tuple>

namespace khaoz::worlddata::tiles {
namespace {

std::optional<std::string_view> payload(const void* data, uint32_t count) {
    if (!count)
        return std::nullopt;
    return std::string_view(static_cast<const char*>(data), count);
}

/// Whether the row of a region says only what its action and the kind of the patch allow.
bool has_valid_shape(const khaoz_tiles_patch_desc& d, const khaoz_tiles_patch_region& r) {
    const bool upsert = r.action == KHAOZ_TILES_UPSERT;
    const bool shared = upsert && d.tag == KHAOZ_TILES_SHARED_LIVE;
    if (r.reserved || r.reserved2 || r.action > KHAOZ_TILES_RETAIN || r.source_action > KHAOZ_TILES_UPSERT ||
        r.cause > KHAOZ_WORLDSTORE_RESIDENCY || upsert != (r.row_bytes != 0) || !valid_span(r.rows, r.row_bytes) ||
        !valid_span(r.canonical, r.canonical_bytes) || shared != (r.plane_count != 0) ||
        shared != (r.planes != nullptr) || !valid_span(r.planes, r.plane_count))
        return false;
    return r.action != KHAOZ_TILES_RETAIN ||
           (d.all_residents && d.expected_base != 0 && r.source_action == KHAOZ_TILES_KEEP);
}

khaoz_status decode(const fp::FpScope& scope, const khaoz_tiles_patch_desc& d, patch_image& image,
                    refusal_detail& error) {
    if ((d.tag != KHAOZ_TILES_TRUSTED_LIVE && d.tag != KHAOZ_TILES_SHARED_LIVE) || d.all_residents > 1 ||
        d.catalog_covered > 1 || d.has_order_cause != d.all_residents ||
        d.order_cause > (d.has_order_cause ? KHAOZ_WORLDSTORE_RESIDENCY : 0) ||
        std::ranges::any_of(d.reserved, [](uint8_t value) { return value != 0; }) ||
        (!d.catalog_covered && d.catalog_action != KHAOZ_TILES_KEEP) || !valid_span(d.header, d.header_bytes) ||
        !valid_span(d.catalog, d.catalog_bytes) || !valid_span(d.regions, d.region_count))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    std::vector<live_region_view> rows;
    rows.reserve(d.region_count);
    uint32_t ordinal = 0;
    bool stale = false;
    for (const auto& r : std::span(d.regions, d.region_count)) {
        const bool resident = r.action == KHAOZ_TILES_UPSERT || r.action == KHAOZ_TILES_RETAIN;
        if (!has_valid_shape(d, r) || r.ordinal != (resident ? ordinal++ : 0))
            return KHAOZ_ERROR_INVALID_ARGUMENT;
        auto& row = rows.emplace_back(
            live_region_view{{r.rx, r.rz}, payload(r.rows, r.row_bytes), payload(r.canonical, r.canonical_bytes)});
        if (!r.planes)
            continue;
        const auto shared = share_planes(std::span(r.planes, r.plane_count), row.planes.emplace());
        if (shared == KHAOZ_ERROR_INVALID_ARGUMENT)
            return shared;
        stale = stale || shared == KHAOZ_ERROR_STALE_HANDLE;
    }
    // A full patch can include explicit removals alongside the ordered resident rows.
    live_view view{payload(d.header, d.header_bytes), static_cast<block_action>(d.catalog_action),
                   payload(d.catalog, d.catalog_bytes), false, rows};
    const auto status = decode_live(scope, view, image, error);
    image.all_residents = d.all_residents != 0;
    return status == KHAOZ_OK && stale ? KHAOZ_ERROR_STALE_HANDLE : status;
}

bool same_identity(const manifest& a, const manifest& b) {
    return a.id == b.id && a.display_name == b.display_name && a.next_object_id == b.next_object_id &&
           a.catalog_paths == b.catalog_paths && a.schema == b.schema && a.format_version == b.format_version &&
           a.source_name == b.source_name;
}

// A load or unload shifts positions without reordering the residents that stay.
bool reordered(const std::vector<region_coord>& lhs, const std::vector<region_coord>& rhs) {
    std::map<std::pair<int32_t, int32_t>, size_t> rank;
    for (size_t i = 0; i < rhs.size(); ++i)
        rank.emplace(std::pair(rhs[i].rx, rhs[i].rz), i);
    std::optional<size_t> last;
    for (const auto& coord : lhs) {
        const auto it = rank.find({coord.rx, coord.rz});
        if (it == rank.end())
            continue;
        if (last && it->second < *last)
            return true;
        last = it->second;
    }
    return false;
}

class transaction {
    const version& previous;
    std::vector<std::function<void(document&)>> writes;

  public:
    explicit transaction(const version& snapshot) : previous(snapshot) {}

    void remove(block_key key, change_cause cause) {
        if (previous.find(key))
            writes.emplace_back([=](document& doc) { doc.remove(key, cause); });
    }

    /// The canonical row of a body that this commit writes, so its revision is the generation of that version.
    void stamp_canonical(block_key key, digest256 digest, change_cause cause) {
        writes.emplace_back([=](document& doc) {
            doc.draft<tile_block<canonical_content>>(key, cause).value = {doc.next_generation(), digest};
        });
    }

    template <class T> void replace(block_key key, T value, change_cause cause) {
        writes.emplace_back([key, cause, data = std::move(value)](document& doc) mutable {
            doc.draft<T>(key, cause) = std::move(data);
        });
    }

    template <class T> void set(block_key key, T value, change_cause cause = change_cause::edit) {
        const auto* old = dynamic_cast<const tile_block<T>*>(previous.find(key));
        if (old && old->value == value)
            return;
        tile_block<T> next;
        next.value = std::move(value);
        replace(key, std::move(next), cause);
    }

    void part(tile_kind kind, manifest&& value, block_action action, change_cause cause) {
        const auto key = tile_key(kind);
        if (action == block_action::clear)
            return remove(key, cause);
        if (action == block_action::keep)
            return;
        const auto* old = dynamic_cast<const tile_block<manifest>*>(previous.find(key));
        if (old && encode_manifest_rows(old->value) == encode_manifest_rows(value))
            return;
        if (kind == manifest_kind && old && !same_identity(old->value, value))
            cause = change_cause::edit;
        tile_block<manifest> next;
        next.value = std::move(value);
        replace(key, std::move(next), cause);
    }

    uint64_t commit(document& doc) {
        if (writes.empty())
            return previous.generation();
        try {
            for (auto& write : writes)
                write(doc);
            return doc.publish()->generation();
        } catch (...) {
            doc.discard_drafts();
            throw;
        }
    }
};

void metadata(transaction& tx, manifest& m, admission& next, change_cause cause) {
    next.header = true;
    next.foliage = m.foliage_action != block_action::keep;
    next.clearance = m.clearance_action != block_action::keep;
    manifest geometry, foliage, clearance;
    geometry.tile_size = std::exchange(m.tile_size, 1.0F);
    geometry.plane_count = std::exchange(m.plane_count, 4);
    geometry.plane_height = std::exchange(m.plane_height, 3.0F);
    foliage.foliage_action = std::exchange(m.foliage_action, block_action::clear);
    foliage.foliage_layers = std::move(m.foliage_layers);
    m.foliage_layers.reset();
    clearance.clearance_action = std::exchange(m.clearance_action, block_action::clear);
    clearance.clearance = std::move(m.clearance);
    m.clearance.reset();
    tx.part(geometry_kind, std::move(geometry), block_action::replace, change_cause::edit);
    tx.part(foliage_kind, std::move(foliage), foliage.foliage_action, change_cause::edit);
    tx.part(clearance_kind, std::move(clearance), clearance.clearance_action, change_cause::edit);
    tx.part(manifest_kind, std::move(m), block_action::replace, cause);
}

coverage resident_coverage(const region_block& body, bool canonical) {
    coverage fields;
    fields.membership = KHAOZ_TILES_RESIDENT;
    fields.objects = body.objects_covered;
    fields.markers = body.markers_covered;
    fields.canonical = canonical;
    for (const auto& plane : body.planes)
        fields.planes.push_back(plane.coverage);
    return fields;
}

/// The body of a region that the base publication holds whole, or null.
const region_block* find_whole_region(const version& base, region_coord coord) {
    const auto* state = admission_of(base);
    if (!state)
        return nullptr;
    const auto row = state->regions.find(tile_key(region_kind, coord));
    const bool whole =
        row != state->regions.end() && row->second.membership == KHAOZ_TILES_RESIDENT && row->second.whole();
    return whole ? find_region(base, coord) : nullptr;
}

void stage_body(transaction& tx, const version& previous, region_block& body, std::optional<std::string>& canonical,
                change_cause cause) {
    const auto coord = body.coord;
    const auto* old = find_region(previous, coord);
    const bool changed = !old || !same_region_rows(*old, body);
    const auto key = tile_key(canonical_kind, coord);
    if (changed)
        tx.replace(tile_key(region_kind, coord), std::move(body), cause);
    if (!canonical) {
        tx.remove(key, cause);
        return;
    }
    const auto digest = sha256(std::as_bytes(std::span(*canonical)));
    if (changed)
        tx.stamp_canonical(key, digest, cause);
    else
        tx.set(key, canonical_content{old->generation(), digest}, cause);
}

/// Keeps the block of the stray objects in step with the bodies that the patch leaves in the world.
void stage_strays(transaction& tx, const version& previous, const khaoz_tiles_patch_desc& d,
                  const std::vector<live_region>& regions) {
    std::set<block_key> replaced;
    bool held = false, lost = false;
    auto cause = change_cause::residency;
    for (size_t i = 0; i < regions.size(); ++i) {
        const auto& delta = d.regions[i];
        // A kept row can still name a region whose body stays, and a retained one always does.
        if (delta.action == KHAOZ_TILES_KEEP || delta.action == KHAOZ_TILES_RETAIN)
            continue;
        const auto& row = regions[i];
        const auto* old = find_region(previous, row.coord);
        const bool before = old && holds_stray(*old);
        const bool after = row.body && holds_stray(*row.body);
        if (before != after && delta.cause == KHAOZ_WORLDSTORE_EDIT)
            cause = change_cause::edit;
        held = held || after;
        lost = lost || (before && !after);
        replaced.insert(tile_key(region_kind, row.coord));
    }
    const auto key = tile_key(strays_kind);
    // The base already has the right answer unless one of its strays went away.
    if (held)
        tx.set(key, stray_objects{}, cause);
    else if (lost && !stores_stray(previous, replaced))
        tx.remove(key, cause);
}

bool stage_rows(transaction& tx, const version& previous, const khaoz_tiles_patch_desc& d, patch_image& image,
                admission& next, refusal_detail& refusal) {
    const auto incomplete = [&](region_coord coord) {
        refusal.admission_reason = KHAOZ_TILES_INCOMPLETE_SCOPE;
        refusal.rx = coord.rx;
        refusal.rz = coord.rz;
        return false;
    };
    std::vector<region_coord> order;
    // Only the journal knows why order changed across batches. An edit row or a reorder of kept residents still wins.
    auto order_cause = static_cast<change_cause>(d.order_cause);
    std::optional<change_cause> source_cause;
    next.all_residents = image.all_residents;
    std::set<block_key> touched;
    for (size_t i = 0; i < image.regions.size(); ++i) {
        auto& row = image.regions[i];
        const auto& delta = d.regions[i];
        const auto key = tile_key(region_kind, row.coord);
        touched.insert(key);
        const auto source = tile_key(source_kind, row.coord);
        const auto cause = static_cast<change_cause>(delta.cause);
        const bool was_resident = previous.find(key) != nullptr;
        const bool retained = delta.action == KHAOZ_TILES_RETAIN;
        const auto* kept = retained ? find_whole_region(previous, row.coord) : nullptr;
        if (retained && !kept)
            return incomplete(row.coord);
        const bool resident = row.body || kept;
        if (resident != was_resident && cause == change_cause::edit)
            order_cause = change_cause::edit;
        if (delta.source_action != KHAOZ_TILES_KEEP && source_cause != change_cause::edit)
            source_cause = cause;
        const auto* known = image.header ? image.header->find_region(row.coord.rx, row.coord.rz) : nullptr;
        if ((delta.source_action == KHAOZ_TILES_UPSERT && !known) ||
            (delta.source_action == KHAOZ_TILES_REMOVE && known))
            return false;
        if (delta.source_action == KHAOZ_TILES_REMOVE && !image.header)
            return incomplete(row.coord);
        if (known && resident)
            return incomplete(row.coord);
        if (image.header && was_resident && delta.action == KHAOZ_TILES_KEEP)
            return incomplete(row.coord);
        const bool loading = resident && !was_resident;
        if ((image.header || loading) && !known && delta.source_action == KHAOZ_TILES_KEEP && previous.find(source))
            return incomplete(row.coord);
        if (delta.source_action == KHAOZ_TILES_REMOVE)
            tx.remove(source, cause);
        if (known)
            tx.set(source, source_hash{known->hash}, cause);
        auto& fields = next.regions[key];
        if (resident)
            order.push_back(row.coord);
        if (kept) {
            fields = resident_coverage(*kept, previous.find(tile_key(canonical_kind, row.coord)) != nullptr);
        } else if (row.body) {
            fields = resident_coverage(*row.body, row.canonical.has_value());
            stage_body(tx, previous, *row.body, row.canonical, cause);
        } else {
            if (delta.action == KHAOZ_TILES_REMOVE) {
                tx.remove(key, cause);
                tx.remove(tile_key(canonical_kind, row.coord), cause);
            } else if (image.all_residents && was_resident)
                return false;
            if (known)
                fields.membership = KHAOZ_TILES_UNLOADED;
            else if (image.header && image.all_residents)
                next.regions.erase(key);
            else if (image.header)
                fields.membership = KHAOZ_TILES_ABSENT;
        }
    }
    if (image.all_residents) {
        for (const auto& entry : previous.entries()) {
            if (entry.key.area != 2)
                continue;
            if (entry.key.kind == region_kind && !touched.contains(entry.key))
                return false;
            if (entry.key.kind == source_kind && image.header && !image.header->find_region(entry.key.x, entry.key.z) &&
                !touched.contains(tile_key(region_kind, {entry.key.x, entry.key.z})))
                return false;
        }
        const auto* listed =
            dynamic_cast<const tile_block<std::vector<region_coord>>*>(previous.find(tile_key(order_kind)));
        if (listed && reordered(listed->value, order))
            order_cause = change_cause::edit;
        tx.set(tile_key(order_kind), std::move(order), order_cause);
    }
    if (image.header) {
        if (image.header->format_version != 1 || image.header->source_name != manifest_text(std::string{}))
            return false;
        for (const auto& [pos, index] : image.header->known) {
            const region_coord coord{pos.first, pos.second};
            const auto key = tile_key(region_kind, coord);
            if (touched.contains(key))
                continue;
            if (previous.find(key))
                return incomplete(coord);
            next.regions[key].membership = KHAOZ_TILES_UNLOADED;
            tx.set(tile_key(source_kind, coord),
                   source_hash{required_row(required_row(image.header->regions).at(index)).hash});
        }
        metadata(tx, *image.header, next, source_cause.value_or(change_cause::edit));
    }
    return true;
}

void normalize_original(region_draft& body) {
    auto trim = [](auto& values) {
        if (values && std::ranges::all_of(*values, [](auto v) { return v == 0; }))
            values.reset();
    };
    trim(body.planes.front().heights);
    for (auto& plane : body.planes) {
        trim(plane.underlay);
        trim(plane.overlay);
        trim(plane.overlay_shape);
        trim(plane.overlay_rotation);
        trim(plane.settings);
    }
    auto position = [](const auto& item) { return std::tie(item.plane, item.z, item.x); };
    std::stable_sort(body.objects.begin(), body.objects.end(), [&](const auto& lhs, const auto& rhs) {
        const auto& a = lhs;
        const auto& b = rhs;
        return std::pair(position(a), a.id) < std::pair(position(b), b.id);
    });
    std::stable_sort(body.markers.begin(), body.markers.end(), [&](const auto& lhs, const auto& rhs) {
        const auto& a = lhs;
        const auto& b = rhs;
        if (position(a) != position(b))
            return position(a) < position(b);
        if (!a.name || !b.name)
            return !a.name && b.name.has_value();
        return ordinal_key(*a.name) < ordinal_key(*b.name);
    });
    // Null DTO properties are omitted. The decoder restores the string initializer for an omitted name.
    auto properties = [](auto& name, auto& tags) {
        if (!name)
            name = std::string{};
        if (tags && tags->empty())
            tags.reset();
    };
    for (auto& item : body.objects) {
        item.rotation = static_cast<int32_t>(static_cast<uint32_t>(item.rotation) & 3U);
        properties(item.archetype_id, item.tags);
    }
    for (auto& item : body.markers) {
        properties(item.name, item.tags);
    }
}
nullable_manifest_text owned_units(text_ref text) {
    if (const auto* units = text.units())
        return std::u16string(*units);
    return std::nullopt;
}

std::optional<manifest_text_rows> owned_tags(tags_ref tags) {
    if (!tags)
        return std::nullopt;
    manifest_text_rows values;
    values.reserve(tags.size());
    for (const auto tag : tags.texts())
        values.push_back(owned_units(tag));
    return values;
}

region_draft original_draft(const region_block& body) {
    region_draft draft;
    draft.coord = body.coord;
    draft.planes = body.planes;
    draft.objects.reserve(object_count(body));
    for (std::size_t slot = 0; slot < object_count(body); ++slot) {
        const auto item = borrowed(object_in(body, slot));
        draft.objects.push_back({item.id, owned_units(item.archetype_id), item.x, item.z, item.plane, item.rotation,
                                 owned_tags(item.tags)});
    }
    draft.markers.reserve(marker_count(body));
    for (std::size_t slot = 0; slot < marker_count(body); ++slot) {
        const auto item = borrowed(marker_in(body, slot));
        draft.markers.push_back({owned_units(item.name), item.x, item.z, item.plane, owned_tags(item.tags)});
    }
    return draft;
}
} // namespace

khaoz_status set_canonical(document& owner, const fp::FpScope& scope, uint64_t receiver, const version& producing,
                           const khaoz_tiles_canonical_desc& desc, refusal_detail& error) {
    const region_coord coord{desc.key.rx, desc.key.rz};
    auto reject = [&](khaoz_tiles_admission_reason reason) {
        error.admission_reason = reason;
        error.rx = coord.rx;
        error.rz = coord.rz;
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    };
    const auto current = owner.lease_current();
    const auto* now = admission_of(*current);
    const auto* from = admission_of(producing);
    if (!now || !from || now->family != family::tiles || from->family != family::tiles)
        return reject(KHAOZ_TILES_WRONG_FAMILY);
    if (receiver != desc.expected_lineage || now->lineage != receiver || from->lineage != receiver)
        return reject(KHAOZ_TILES_WRONG_LINEAGE);
    const auto* body = find_region(producing, coord);
    if (!body || body != find_region(*current, coord) || body->generation() != desc.revision)
        return reject(KHAOZ_TILES_STALE_BASE);
    const auto key = tile_key(region_kind, coord);
    auto original = [&](const admission& state) {
        const auto it = state.regions.find(key);
        return it != state.regions.end() && it->second.verified_original && it->second.whole();
    };
    if (!original(*from) || !original(*now) || !canonical_writable(*body))
        return reject(KHAOZ_TILES_INCOMPLETE_SCOPE);
    if (!desc.canonical.count)
        return reject(KHAOZ_TILES_MISSING_CANONICAL);
    const void* data = desc.canonical.bytes;
    std::string_view text(static_cast<const char*>(data), desc.canonical.count);
    region_block decoded;
    refusal_detail ignored;
    const auto status =
        decode_region_body(scope, {text, {}, coord}, static_cast<int32_t>(body->planes.size()), decoded, ignored);
    if (status != KHAOZ_OK && status != KHAOZ_ERROR_INVALID_ARGUMENT)
        return status;
    if (status != KHAOZ_OK)
        return reject(KHAOZ_TILES_CANONICAL_MISMATCH);
    auto expected = original_draft(*body);
    normalize_original(expected);
    if (!same_region_rows(decoded, store_region(std::move(expected))))
        return reject(KHAOZ_TILES_CANONICAL_MISMATCH);
    transaction tx(*current);
    tx.set(tile_key(canonical_kind, coord), canonical_content{desc.revision, sha256(std::as_bytes(std::span(text)))});
    auto next = *now;
    next.regions.at(key).canonical = true;
    tx.set(tile_key(admission_kind), std::move(next));
    tx.commit(owner);
    return KHAOZ_OK;
}

khaoz_tiles_publication_info publish_catalog(document& owner, const version& previous, admission next,
                                             std::optional<catalog_block> replacement) {
    transaction tx(previous);
    if (replacement)
        tx.replace(tile_key(catalog_kind), std::move(*replacement), change_cause::edit);
    khaoz_tiles_publication_info info{next.lineage, 0, next.binding, next.selection, 0};
    tx.set(tile_key(admission_kind), std::move(next));
    info.generation = tx.commit(owner);
    return info;
}

khaoz_status apply_patch(document& owner, const fp::FpScope& scope, const patch_view& patch, refusal_detail& refusal) {
    refusal = {};
    patch.info = {};
    const auto& d = patch.desc;
    const auto snapshot = owner.lease_current();
    const auto* old = admission_of(*snapshot);
    const auto refuse = [&](khaoz_tiles_admission_reason reason) {
        refusal.admission_reason = reason;
        return KHAOZ_OK;
    };
    if (d.byte_size != sizeof(d))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (d.abi_version != KHAOZ_NATIVE_ABI_VERSION)
        return KHAOZ_ERROR_UNSUPPORTED;
    if ((old && old->family != family::tiles) || (!old && snapshot->generation() != 0))
        return refuse(KHAOZ_TILES_WRONG_FAMILY);
    const bool bootstrap = d.expected_base == 0 && d.lineage == 0;
    if (!patch.receiver || (old && old->lineage != patch.receiver) ||
        (!bootstrap && (!old || d.lineage != old->lineage)))
        return refuse(KHAOZ_TILES_WRONG_LINEAGE);
    if (old && old->selection == KHAOZ_TILES_BUILDING)
        return refuse(KHAOZ_TILES_CATALOG_UNAVAILABLE);
    if (d.expected_base != snapshot->generation())
        return refuse(KHAOZ_TILES_STALE_BASE);
    patch_image image;
    if (const auto status = decode(scope, d, image, refusal); status != KHAOZ_OK)
        return status;
    admission next;
    next.lineage = patch.receiver;
    next.last_binding = old ? old->last_binding : 0;
    next.catalog = d.catalog_covered != 0;
    transaction tx(*snapshot);
    if (image.catalog_action == block_action::keep) {
        if (old) {
            next.selection = old->selection;
            next.binding = old->binding;
        }
        if (next.binding != d.prior_binding)
            return refuse(KHAOZ_TILES_WRONG_BINDING);
    } else if (image.catalog) {
        if (next.last_binding == UINT64_MAX)
            return KHAOZ_ERROR_INTERNAL;
        next.selection = KHAOZ_TILES_COMPLETE;
        next.binding = ++next.last_binding;
        tx.replace(tile_key(catalog_kind), std::move(*image.catalog), change_cause::edit);
    } else
        tx.remove(tile_key(catalog_kind), change_cause::edit);
    stage_strays(tx, *snapshot, d, image.regions);
    if (!stage_rows(tx, *snapshot, d, image, next, refusal))
        return refusal.admission_reason ? KHAOZ_OK : KHAOZ_ERROR_INVALID_ARGUMENT;
    khaoz_tiles_publication_info info{next.lineage, 0, next.binding, next.selection, 0};
    tx.set(tile_key(admission_kind), std::move(next));
    info.generation = tx.commit(owner);
    patch.info = info;
    return KHAOZ_OK;
}
} // namespace khaoz::worlddata::tiles
