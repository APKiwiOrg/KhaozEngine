#include "water_scope_witness.hpp"

#include "map_text.hpp"
#include "normal_form.hpp"
#include "root_surfaces.hpp"

#include <algorithm>
#include <utility>

namespace khaoz::worlddata::map {
namespace {

using rows = std::vector<scene_resource_identity>;

std::uint64_t key_bytes(const scene_resource_identity& row) noexcept { return 64U + row.kind.size() + row.id.size(); }

std::uint64_t rows_bytes(const rows& rows) noexcept {
    auto bytes = static_cast<std::uint64_t>(sizeof(scene_resource_identity)) * (rows.capacity() - rows.size());
    for (const auto& row : rows)
        bytes += key_bytes(row);
    return bytes;
}

rows ordered(std::span<const scene_resource_identity> parent, std::span<const scene_resource_identity> extra) {
    std::set<std::pair<std::string_view, std::string_view>> seen;
    rows result;
    result.reserve(parent.size() + extra.size());
    for (const auto& list : {parent, extra})
        for (const auto& row : list)
            if (seen.emplace(row.kind, row.id).second)
                result.push_back(row);
    return result;
}

} // namespace

std::uint64_t water_scope_witness_bytes(const scene_witness& value) noexcept {
    return 192U + value.closure_hash.size() + value.generation.size() + value.scope_digest.size() +
           rows_bytes(value.required) + rows_bytes(value.present) + rows_bytes(value.known_empty) +
           rows_bytes(value.unavailable);
}

void water_scope_witness_inventory::insert(keys& target, scene_resource_identity row,
                                           scene_acquisition_admission::workspace& workspace, first_seen* order) {
    if (target.contains(row))
        return;
    workspace.reserve(32U + key_bytes(row) + (order ? 8U : 0U));
    const auto position = target.insert(std::move(row)).first;
    if (order)
        order->push_back(&*position);
}

void water_scope_witness_inventory::record(scene_witness witness, scene_acquisition_admission::workspace& workspace) {
    workspace.reserve(32U + witness.scope_digest.size());
    scopes_.push_back(std::move(witness.scope_digest));
    for (auto& row : witness.required)
        insert(required_, std::move(row), workspace);
    for (auto& row : witness.present)
        insert(present_, std::move(row), workspace);
    for (auto& row : witness.known_empty)
        insert(empty_, std::move(row), workspace, &empty_order_);
    for (auto& row : witness.unavailable)
        insert(unavailable_, std::move(row), workspace, &unavailable_order_);
}

void water_scope_witness_inventory::cell(std::string id, scene_acquisition_admission::workspace& workspace) {
    workspace.reserve(32U + id.size());
    cells_.push_back(std::move(id));
}

std::string water_scope_witness_inventory::scope_digest(const fp::FpScope& scope, std::string_view policy) const {
    std::vector<std::string_view> scopes(scopes_.begin(), scopes_.end());
    std::vector<std::string_view> cells(cells_.begin(), cells_.end());
    std::ranges::sort(scopes, ordinal_less{});
    std::ranges::sort(cells, ordinal_less{});
    auto hash = digest_stream("");
    std::string buffer;
    form_writer out(scope, buffer, member_order::written, hash);
    out.array([&] {
        out.text(policy);
        for (const auto id : scopes)
            out.text(id);
        for (const auto id : cells)
            out.text(id);
    });
    out.flush();
    return hex_text(hash.digest());
}

water_scope_witnesses water_scope_witness_inventory::finish(const fp::FpScope& fp, const scene_witness& parent,
                                                            std::string_view policy, bool complete,
                                                            scene_acquisition_admission::workspace* workspace) const {
    if (workspace) {
        auto bytes = 512U + 2U * water_scope_witness_bytes(parent) + 8U * (scopes_.size() + cells_.size());
        for (const auto& group : {&required_, &present_, &empty_, &unavailable_})
            for (const auto& row : *group)
                bytes += 2U * key_bytes(row) + 64U;
        for (const auto& id : cells_)
            bytes += 4U * (64U + 9U + id.size()) + 128U;
        workspace->reserve(bytes);
    }

    scene_witness acquired;
    acquired.closure_hash = parent.closure_hash;
    acquired.generation = parent.generation;
    acquired.scope_digest = scope_digest(fp, policy);
    const auto keys_of = [&](const keys& found, bool append_cells) {
        rows result;
        result.reserve(found.size() + (append_cells ? cells_.size() : 0U));
        result.insert(result.end(), found.begin(), found.end());
        if (append_cells) {
            for (const auto& id : cells_)
                result.push_back({"WaterCell", id});
            std::ranges::sort(result, scene_identity_less{});
            const auto excess = std::ranges::unique(result, [](const auto& left, const auto& right) {
                return left.kind == right.kind && left.id == right.id;
            });
            result.erase(excess.begin(), excess.end());
        }
        return result;
    };
    acquired.required = keys_of(required_, true);
    acquired.present = keys_of(present_, complete);
    if (complete)
        for (const auto* row : empty_order_)
            acquired.known_empty.push_back(*row);
    for (const auto* row : unavailable_order_)
        acquired.unavailable.push_back(*row);
    acquired.complete_for_scope = complete;

    scene_witness requested;
    requested.closure_hash = parent.closure_hash;
    requested.generation = parent.generation;
    requested.scope_digest = parent.scope_digest;
    requested.complete_for_scope = complete;
    requested.required = ordered(parent.required, acquired.required);
    requested.present = ordered(parent.present, acquired.present);
    if (complete)
        requested.known_empty = parent.known_empty;
    requested.unavailable = acquired.unavailable;
    return {std::move(requested), std::move(acquired)};
}

} // namespace khaoz::worlddata::map
