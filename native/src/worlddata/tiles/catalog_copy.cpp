#include "catalog_copy.hpp"

#include "abi/abi_version.hpp"
#include "abi/utf8.hpp"
#include "admission.hpp"
#include "catalog_rows.hpp"
#include "common/fp_scope.hpp"
#include "version_facts.hpp"
#include "wire.hpp"

#include <cstring>
#include <stdexcept>
#include <utility>

namespace khaoz::worlddata::tiles {
namespace {

khaoz_tiles_publication_info publish_catalog(document& owner, const version& previous, admission next,
                                             std::optional<catalog_block> replacement) {
    const auto* old = admission_of(previous);
    const bool changed = !old || *old != next;
    khaoz_tiles_publication_info info{next.lineage, previous.generation(), next.binding, next.selection, 0};
    if (!replacement && !changed)
        return info;
    try {
        constexpr auto cause = change_cause::edit;
        if (replacement)
            owner.draft<catalog_block>(tile_key(catalog_kind), cause) = std::move(*replacement);
        if (changed)
            owner.draft<admission_block>(tile_key(admission_kind), cause).value = std::move(next);
        const auto snapshot = owner.prepare();
        for (const auto fact : {version_fact::complete, version_fact::consistent, version_fact::readable,
                                version_fact::checked_rows, version_fact::foliage_sound})
            if (previous.remembers(fact))
                snapshot->remember(fact);
        if (!owner.publish(*snapshot))
            throw std::logic_error("A staged catalog version must be the newest version");
        info.generation = snapshot->generation();
        return info;
    } catch (...) {
        owner.discard_drafts();
        throw;
    }
}

khaoz_status deny(refusal_detail& error, khaoz_tiles_admission_reason reason) {
    error.admission_reason = reason;
    return KHAOZ_ERROR_INVALID_ARGUMENT;
}

const admission* inspect(const catalog_request& request, const version& current, bool starting = false) {
    if (request.owner.hidden_version_waits()) {
        request.error.admission_reason = KHAOZ_TILES_STALE_BASE;
        return nullptr;
    }
    const auto* state = admission_of(current);
    if (!state || state->family != family::tiles)
        request.error.admission_reason = KHAOZ_TILES_WRONG_FAMILY;
    else if (!state->from_files)
        request.error.admission_reason = KHAOZ_TILES_STALE_BASE;
    else if (state->lineage != request.lineage)
        request.error.admission_reason = KHAOZ_TILES_WRONG_LINEAGE;
    else if (!starting && (!request.active || state->selection != KHAOZ_TILES_BUILDING || !state->attempt))
        request.error.admission_reason = KHAOZ_TILES_CATALOG_NOT_BUILDING;
    else
        return state;
    return nullptr;
}

khaoz_status merge_input(const fp::FpScope& scope, const khaoz_tiles_catalog_source* input, catalog_block& merged,
                         refusal_detail& error) {
    if (!valid_span(input, 1) || input->byte_size != sizeof(*input))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    if (input->abi_version != current_abi_version())
        return KHAOZ_ERROR_UNSUPPORTED;
    if (input->reserved || input->is_file > 1 || (input->is_file && !input->name_bytes) ||
        !valid_span(input->name, input->name_bytes) || !valid_span(input->bytes, input->count))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto view = [](const void* data, uint32_t count) {
        return count ? std::string_view(static_cast<const char*>(data), count) : std::string_view{};
    };
    const catalog_source source{view(input->bytes, input->count), view(input->name, input->name_bytes),
                                input->is_file != 0};
    if (!abi::valid_utf8(source.name) || !abi::valid_utf8(source.text))
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    catalog_block part;
    const auto status = parse_catalog(scope, source, part, error);
    return status == KHAOZ_OK ? merge_source(merged, part, error) : status;
}
} // namespace

khaoz_status begin_catalog(const catalog_request& request, uint32_t count) {
    const auto current = request.owner.lease_current();
    const auto* old = inspect(request, *current, true);
    if (!old)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto* header = dynamic_cast<const tile_block<manifest>*>(current->find(tile_key(manifest_kind)));
    if (!header || header->value.source_name == manifest_text(std::string{}))
        return deny(request.error, KHAOZ_TILES_INCOMPLETE_SCOPE);
    auto next = *old;
    next.selection = KHAOZ_TILES_BUILDING;
    next.binding = 0;
    next.attempt = catalog_attempt{count, 0};
    request.info = publish_catalog(request.owner, *current, std::move(next), catalog_block{});
    return KHAOZ_OK;
}

khaoz_status append_catalog(const catalog_request& request, const fp::FpScope& scope, uint32_t ordinal,
                            const khaoz_tiles_catalog_source* input) {
    const auto current = request.owner.lease_current();
    const auto* old = inspect(request, *current);
    if (!old)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto& attempt = required_row(old->attempt);
    if (ordinal != attempt.next || ordinal >= attempt.count)
        return deny(request.error, KHAOZ_TILES_CATALOG_ORDINAL);
    const auto* previous = dynamic_cast<const catalog_block*>(current->find(tile_key(catalog_kind)));
    if (!previous)
        return KHAOZ_ERROR_INTERNAL;
    auto merged = *previous;
    if (const auto status = merge_input(scope, input, merged, request.error); status != KHAOZ_OK)
        return status;
    auto next = *old;
    next.attempt = catalog_attempt{attempt.count, ordinal + 1};
    request.info = publish_catalog(request.owner, *current, std::move(next), std::move(merged));
    return KHAOZ_OK;
}

khaoz_status finish_catalog(const catalog_request& request) {
    const auto current = request.owner.lease_current();
    const auto* old = inspect(request, *current);
    if (!old)
        return KHAOZ_ERROR_INVALID_ARGUMENT;
    const auto& attempt = required_row(old->attempt);
    if (attempt.next != attempt.count)
        return deny(request.error, KHAOZ_TILES_CATALOG_INCOMPLETE);
    if (old->last_binding == UINT64_MAX)
        return KHAOZ_ERROR_INTERNAL;
    auto next = *old;
    next.selection = KHAOZ_TILES_COMPLETE;
    next.binding = ++next.last_binding;
    next.attempt.reset();
    request.info = publish_catalog(request.owner, *current, std::move(next), std::nullopt);
    return KHAOZ_OK;
}

khaoz_status copy_catalog(const version& snapshot, const khaoz_tiles_read_context& context,
                          const khaoz_tiles_catalog_buffers& buffers, khaoz_tiles_catalog_counts& counts,
                          refusal_detail& error) {
    requirement req{};
    req.context = context;
    req.operation = KHAOZ_TILES_CATALOG;
    if (const auto checked = admit(snapshot, req); checked.reason)
        return deny(error, *checked.reason);
    const auto* selected = catalog(snapshot);
    if (!selected)
        return KHAOZ_ERROR_INTERNAL;
    size_t offset = 0;
    const auto rows = encode_catalog_rows(selected->rows(), &offset);
    if (offset > UINT32_MAX || rows.size() - offset > UINT32_MAX)
        return KHAOZ_ERROR_UNSUPPORTED;
    counts.lineage = context.expected_lineage;
    counts.binding = context.expected_binding;
    counts.materials_required = static_cast<uint32_t>(offset);
    counts.archetypes_required = static_cast<uint32_t>(rows.size() - offset);
    if (buffers.material_capacity < counts.materials_required ||
        buffers.archetype_capacity < counts.archetypes_required)
        return KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
    std::memcpy(buffers.materials, rows.data(), offset);
    std::memcpy(buffers.archetypes, rows.data() + offset, counts.archetypes_required);
    counts.materials_written = counts.materials_required;
    counts.archetypes_written = counts.archetypes_required;
    return KHAOZ_OK;
}
} // namespace khaoz::worlddata::tiles
