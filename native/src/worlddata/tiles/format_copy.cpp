#include "format_copy.hpp"

#include "../common/ordinal_fold.hpp"
#include "common/fp_scope.hpp"
#include "manifest_rows.hpp"
#include "region_rows.hpp"
#include "region_source.hpp"
#include "resident_order.hpp"
#include "version_facts.hpp"

#include <cstring>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {
template <class Write>
void publish(document& owner, const admission& state, khaoz_tiles_publication_info& info, change_cause cause,
             uint32_t facts, Write write) {
    try {
        write();
        owner.draft<admission_block>(tile_key(admission_kind), cause).value = state;
        const auto snapshot = owner.prepare();
        snapshot->remember(facts);
        if (!owner.publish(*snapshot))
            throw std::logic_error("A staged file version must be the newest version");
        info = {state.lineage, snapshot->generation(), state.binding, state.selection, 0};
    } catch (...) {
        owner.discard_drafts();
        throw;
    }
}

khaoz_status denied(refusal_detail& error, khaoz_tiles_admission_reason reason) {
    error.admission_reason = reason;
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

const admission* inspect(const version& snapshot, khaoz_tiles_operation operation, region_coord coord,
                         refusal_detail& error) {
    const auto* state = admission_of(snapshot);
    requirement req{};
    req.context.expected_lineage = state ? state->lineage : 0;
    req.operation = static_cast<uint8_t>(operation);
    req.rx = coord.rx;
    req.rz = coord.rz;
    const auto result = admit(snapshot, req);
    if (!result.reason)
        return state;
    error.admission_reason = result.reason;
    if (!result.field.empty()) {
        error.field.emplace(result.field);
        error.rx = coord.rx;
        error.rz = coord.rz;
    }
    return nullptr;
}

struct output {
    uint8_t* dst;
    uint32_t capacity;
    uint32_t& written;
    uint32_t& required;
    std::string_view data;

    void fill() const {
        if (required)
            std::memcpy(dst, data.data(), required);
        written = required;
    }
};

khaoz_status send(output rows, output extra) {
    if (rows.data.size() > UINT32_MAX || extra.data.size() > UINT32_MAX)
        return KHAOZ_ERROR_UNSUPPORTED;
    rows.required = static_cast<uint32_t>(rows.data.size());
    extra.required = static_cast<uint32_t>(extra.data.size());
    if (rows.capacity < rows.required || extra.capacity < extra.required)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    rows.fill();
    extra.fill();
    return KHAOZ_OK;
}
} // namespace

khaoz_status stage_manifest(document& owner, const fp::FpScope& scope, uint64_t lineage, manifest_input input,
                            khaoz_tiles_publication_info& info, refusal_detail& error) {
    if (owner.hidden_version_waits())
        return denied(error, KHAOZ_TILES_STALE_BASE);
    const auto current = owner.lease_current();
    if (current->generation() != 0)
        return denied(error, admission_of(*current) ? KHAOZ_TILES_STALE_BASE : KHAOZ_TILES_WRONG_FAMILY);
    manifest header;
    if (auto status = parse_manifest(scope, input, header, error); status != KHAOZ_OK)
        return status;
    admission state;
    state.lineage = lineage;
    state.from_files = true;
    for (const auto& row : required_row(header.regions)) {
        const auto& item = required_row(row);
        state.regions.set({tile_key(region_kind, {item.rx, item.rz}), {}});
    }
    constexpr auto cause = change_cause::edit;
    constexpr auto facts =
        version_fact::complete | version_fact::consistent | version_fact::readable | version_fact::checked_rows;
    publish(owner, state, info, cause, facts, [&] {
        for (const auto& row : required_row(header.regions)) {
            const auto& item = required_row(row);
            const auto key = tile_key(source_kind, {item.rx, item.rz});
            owner.draft<tile_block<source_hash>>(key, cause).value = {item.hash, false};
        }
        auto& geometry = owner.draft<tile_block<manifest>>(tile_key(geometry_kind), cause).value;
        geometry.tile_size = std::exchange(header.tile_size, 1.0F);
        geometry.plane_count = std::exchange(header.plane_count, 4);
        geometry.plane_height = std::exchange(header.plane_height, 3.0F);
        if (header.foliage_layers) {
            auto& foliage = owner.draft<tile_block<manifest>>(tile_key(foliage_kind), cause).value;
            foliage.foliage_layers = std::exchange(header.foliage_layers, std::nullopt);
            foliage.foliage_action = std::exchange(header.foliage_action, block_action::clear);
        }
        if (header.clearance) {
            auto& clearance = owner.draft<tile_block<manifest>>(tile_key(clearance_kind), cause).value;
            clearance.clearance = std::exchange(header.clearance, std::nullopt);
            clearance.clearance_action = std::exchange(header.clearance_action, block_action::clear);
        }
        owner.draft<tile_block<manifest>>(tile_key(manifest_kind), cause).value = std::move(header);
        owner.draft<tile_block<resident_order>>(tile_key(order_kind), cause);
    });
    return KHAOZ_OK;
}

khaoz_status stage_region(document& owner, const fp::FpScope& scope, uint64_t lineage, region_input input,
                          khaoz_tiles_publication_info& info, refusal_detail& error) {
    if (owner.hidden_version_waits())
        return denied(error, KHAOZ_TILES_STALE_BASE);
    const auto current = owner.lease_current();
    if (is_handed_over(*current))
        return denied(error, KHAOZ_TILES_STALE_BASE);
    const auto* old = inspect(*current, KHAOZ_TILES_MANIFEST, {}, error);
    if (!old)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (old->lineage != lineage)
        return denied(error, KHAOZ_TILES_WRONG_LINEAGE);
    const auto* header = tile_part<manifest>(*current, manifest_kind);
    const auto* geometry = tile_part<manifest>(*current, geometry_kind);
    if (!header || !geometry || header->source_name == manifest_text(std::string{}))
        return denied(error, KHAOZ_TILES_INCOMPLETE_SCOPE);
    const auto coord = input.requested;
    const auto* entry = header->find_region(coord.rx, coord.rz);
    if (!entry) {
        error.reason = KHAOZ_TILES_REASON_REGION_MISSING;
        error.rx = coord.rx;
        error.rz = coord.rz;
        error.source_name.emplace(input.source_name);
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    }
    region_block body;
    if (const auto status = parse_region(scope, input, *entry, geometry->plane_count, body, error); status != KHAOZ_OK)
        return status;
    auto next = *old;
    const auto key = tile_key(region_kind, coord);
    const auto* previous = next.regions.find(key);
    if (!previous)
        throw std::out_of_range("The file is absent from admission");
    auto fields = previous->value;
    if (fields.verified_original) {
        info = {lineage, current->generation(), next.binding, next.selection, 0};
        return KHAOZ_OK;
    }
    if (fields.membership != KHAOZ_TILES_UNLOADED)
        return denied(error, KHAOZ_TILES_INCOMPLETE_SCOPE);
    fields.membership = KHAOZ_TILES_RESIDENT;
    fields.verified_original = true;
    next.regions.set({key, fields});
    constexpr auto cause = change_cause::residency;
    constexpr auto strays = tile_key(strays_kind);
    // The region had no body before, so no stray can go away.
    const bool stray = holds_stray(body);
    const bool first_stray = stray && !current->find(strays);
    uint32_t facts = 0;
    for (const auto fact :
         {version_fact::complete, version_fact::consistent, version_fact::readable, version_fact::checked_rows})
        if (current->remembers(fact))
            facts |= fact;
    publish(owner, next, info, cause, facts, [&] {
        owner.draft<region_block>(key, cause) = std::move(body);
        owner.set_draft_candidates(key, stray ? stray_candidate : 0);
        constexpr auto order_key = tile_key(order_kind);
        if (tile_part<std::vector<region_coord>>(*current, order_kind))
            owner.draft<tile_block<std::vector<region_coord>>>(order_key, cause).value.push_back(coord);
        else
            owner.draft<tile_block<resident_order>>(order_key, cause).value.append(coord, owner.next_generation(), 0);
        owner.draft<tile_block<source_hash>>(tile_key(source_kind, coord), cause).value.verified_original = true;
        if (first_stray)
            owner.draft<tile_block<stray_objects>>(strays, cause);
    });
    return KHAOZ_OK;
}

khaoz_status copy_manifest(const version& snapshot, const khaoz_tiles_manifest_buffers& buffers,
                           khaoz_tiles_manifest_counts& counts, refusal_detail& error) {
    const auto* state = inspect(snapshot, KHAOZ_TILES_MANIFEST, {}, error);
    if (!state)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto* header = tile_part<manifest>(snapshot, manifest_kind);
    const auto* geometry = tile_part<manifest>(snapshot, geometry_kind);
    if (!header || !geometry)
        return KHAOZ_ERROR_INTERNAL;
    auto m = *header;
    m.tile_size = geometry->tile_size;
    m.plane_count = geometry->plane_count;
    m.plane_height = geometry->plane_height;
    if (const auto* foliage = tile_part<manifest>(snapshot, foliage_kind)) {
        m.foliage_action = foliage->foliage_action;
        m.foliage_layers = foliage->foliage_layers;
    }
    if (const auto* clearance = tile_part<manifest>(snapshot, clearance_kind)) {
        m.clearance_action = clearance->clearance_action;
        m.clearance = clearance->clearance;
    }
    std::string flags;
    if (state->from_files) {
        for (const auto& row : required_row(m.regions)) {
            const auto& item = required_row(row);
            const auto pos = inspect_region(snapshot, {item.rx, item.rz});
            if (!pos)
                return denied(error, KHAOZ_TILES_INCOMPLETE_SCOPE);
            flags.push_back(static_cast<char>(pos->membership == KHAOZ_TILES_RESIDENT));
        }
    } else {
        auto& rows = m.regions.emplace();
        for (const auto row : known_regions(snapshot)) {
            const auto* source = tile_part<source_hash>(snapshot, source_kind, row.coord());
            if (!source)
                return KHAOZ_ERROR_INTERNAL;
            rows.emplace_back(manifest_region{row.key.x, row.key.z, source->text});
            flags.push_back(0);
        }
        const auto loaded = order_of(snapshot);
        if (!loaded)
            return KHAOZ_ERROR_INTERNAL;
        for (const auto coord : *loaded) {
            rows.emplace_back(manifest_region{coord.rx, coord.rz, std::nullopt});
            flags.push_back(1);
        }
    }
    const auto rows = encode_manifest_rows(m);
    counts.lineage = state->lineage;
    return send({buffers.rows, buffers.row_capacity, counts.rows_written, counts.rows_required, rows},
                {buffers.loaded, buffers.loaded_capacity, counts.loaded_written, counts.loaded_required, flags});
}

khaoz_status copy_region(const version& snapshot, region_coord key, const khaoz_tiles_region_buffers& buffers,
                         khaoz_tiles_region_counts& counts, refusal_detail& error) {
    const auto* state = inspect(snapshot, KHAOZ_TILES_REGION, key, error);
    if (!state)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto* body = find_region(snapshot, key);
    if (!body)
        return KHAOZ_ERROR_INTERNAL;
    const auto resident = inspect_region(snapshot, key);
    const auto* fields = resident ? resident->file : nullptr;
    std::string hash;
    if (fields && fields->verified_original) {
        const auto* source = tile_part<source_hash>(snapshot, source_kind, key);
        if (!source || !source->verified_original || !source->text)
            return KHAOZ_ERROR_INTERNAL;
        hash = folded_member_name(file_text(required_row(source->text)));
    }
    const auto rows = encode_region_rows(*body);
    counts.lineage = state->lineage;
    counts.revision = body->generation();
    counts.key = {key.rx, key.rz};
    counts.canonical_valid = 1;
    counts.verified_original = static_cast<uint32_t>(fields && fields->verified_original);
    return send({buffers.rows, buffers.row_capacity, counts.rows_written, counts.rows_required, rows},
                {buffers.hash, buffers.hash_capacity, counts.hash_written, counts.hash_required, hash});
}
} // namespace khaoz::worlddata::tiles
