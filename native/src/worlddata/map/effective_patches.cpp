#include "effective_patches.hpp"

#include "effective_children.hpp"
#include "patch_storage.hpp"
#include "prefab_document_values.hpp"

#include <limits>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

digest256 patch_hash(const patch_digest_result& result) {
    if (const auto* error = std::get_if<refusal>(&result))
        reject(*error);
    return std::get<digest256>(result);
}

} // namespace

std::uint64_t effective_patch_payload::row_bytes() const noexcept {
    return sizeof(surface_patch) * generated.capacity() + sizeof(std::vector<topology_record>) * records.capacity();
}

void effective_patch_storage::add_surface(const prefab_surface_child& child) {
    for (const auto& patch : child.patches) {
        auto [at, inserted] = patches_.try_emplace(patch.data().key);
        if (!inserted)
            reject(refusal(reason::prefab_state_unreadable));
        at->second.source = &patch;
        for (const auto& record : patch.data().records)
            record_ids_.insert(record.id);
    }
}

void effective_patch_storage::add_record(const effective_child& child) {
    const auto& value = std::get<prefab_record_child>(child.payload->value);
    const auto records = value.envelope.data().records;
    if (records.empty())
        reject(refusal(reason::prefab_state_unreadable));
    const auto& record = records.front();
    const auto fail = [&](reason code) {
        refusal error(code);
        prefab_document::child_subject(error, child.key);
        error.child_kind("Record").entity_id(record.id).record_id(record.id).patch(value.anchor);
        reject(error);
    };
    const auto where = patches_.find(value.anchor);
    if (where == patches_.end())
        fail(reason::reference_missing);
    if (!record_ids_.insert(record.id).second)
        fail(reason::identity_duplicate);
    auto& row = where->second;
    if (row.records.empty()) {
        const auto initial = row.source->data().records;
        row.records.assign(initial.begin(), initial.end());
    }
    row.records.push_back(record);
}

void effective_patch_storage::seal_generated() {
    for (auto& [key, row] : patches_) {
        auto view = row.source->data();
        if (!row.records.empty())
            view.records = row.records;
        row.installed.emplace(patch_storage::retain_view(view));
        row.hash = patch_hash(surface_patch_digest(*row.installed));
        row.digest = hex_text(row.hash);
    }
}

void effective_patch_storage::add_authored(const map_root& root) {
    const auto source = root.patches();
    const auto known = root.patch_digests();
    for (std::size_t i = 0; i < source.size(); ++i)
        put_authored(source[i], i < known.size() ? &known[i] : nullptr);
}

void effective_patch_storage::add_authored(std::span<const effective_authored_patch> selected) {
    for (const auto& row : selected) {
        if (!row.patch)
            reject(refusal(reason::prefab_state_unreadable));
        const auto known = row.digest ? std::optional<patch_digest_result>(*row.digest) : std::nullopt;
        put_authored(*row.patch, known ? &*known : nullptr, row.held);
    }
}

void effective_patch_storage::put_authored(const surface_patch& patch, const patch_digest_result* known,
                                           const held_record_ids* held) {
    const auto [where, inserted] = patches_.try_emplace(patch.data().key);
    if (!inserted)
        reject(refusal(reason::prefab_state_unreadable));
    auto& row = where->second;
    row.source = &patch;
    row.held = held;
    row.hash = known ? patch_hash(*known) : patch_hash(surface_patch_digest(patch));
    row.digest = hex_text(row.hash);
}

effective_patch_payload effective_patch_storage::finish() && {
    effective_patch_payload result;
    result.generated.reserve(static_cast<std::size_t>(
        std::ranges::count_if(patches_, [](const auto& entry) { return entry.second.installed.has_value(); })));
    result.records.reserve(static_cast<std::size_t>(
        std::ranges::count_if(patches_, [](const auto& entry) { return !entry.second.records.empty(); })));
    result.digests.reserve(patches_.size());
    result.rows.reserve(patches_.size());
    for (auto& [key, row] : patches_) {
        const surface_patch* patch = row.source;
        if (auto* installed = row.installed ? &*row.installed : nullptr) {
            patch = &result.generated.emplace_back(std::move(*installed));
            if (!row.records.empty())
                result.records.push_back(std::move(row.records));
        }
        result.rows.push_back({patch, result.digests.emplace_back(std::move(row.digest)), row.held});
    }
    return result;
}

std::vector<patch_digest> effective_patch_storage::surface(std::string_view id) const {
    constexpr auto minimum = std::numeric_limits<std::int64_t>::min();
    auto first = patches_.lower_bound({id, minimum, minimum});
    std::vector<patch_digest> result;
    for (; first != patches_.end() && first->first.surface_id == id; ++first)
        result.push_back({first->first, first->second.hash});
    return result;
}

} // namespace khaoz::worlddata::map
