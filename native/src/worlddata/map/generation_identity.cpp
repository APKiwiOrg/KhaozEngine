#include "generation_identity.hpp"

#include "foliage_json.hpp"
#include "generation_files.hpp"
#include "root_surfaces.hpp"

#include "common/fp_scope.hpp"

#include <map>
#include <new>
#include <string>
#include <utility>
#include <vector>

namespace khaoz::worlddata::map {
namespace {

using reason = refusal_reason;

struct pinned_file {
    std::string_view kind;
    std::string_view sha256;
};

/// MapStoredSurfaceSource.RequireIdentityStorage. What the refusal of the file names already stays.
map_tile_failure unavailable(surface_patch_status status, pinned_file file, const surface_page_key* patch,
                             std::optional<refusal> detail = {}) {
    auto error = detail ? std::move(*detail) : refusal(reason::pinned_content_unavailable).subject_kind(file.kind);
    if (!error.has(refusal_field::patch_status))
        error.patch_status(static_cast<std::uint8_t>(status));
    if (!error.has(refusal_field::expected_hash))
        error.expected_hash(file.sha256);
    if (patch != nullptr && !error.has(refusal_field::patch))
        error.patch(patch->view());
    return map_tile_failure{std::move(error), {}};
}

struct pinned_entry {
    const surface_index_entry* entry;
    const patch_content_cell* cell;
};
using pinned_entries = std::map<patch_key_view, pinned_entry, surface_detail::key_less>;

std::optional<map_tile_failure> read_entries(const generation_files& files, pinned_entries& entries) {
    page_account account;
    const auto& directory = files.index().directory();
    for (std::size_t at = 0; at < directory.size(); ++at) {
        const auto pages = files.directory(at, account);
        if (const auto* status = std::get_if<surface_patch_status>(&pages))
            return unavailable(*status, {"directory", directory[at].sha256}, nullptr);
        const auto& content = **std::get_if<std::shared_ptr<const directory_content>>(&pages);
        for (std::size_t row = 0; row < content.pages.size(); ++row) {
            const auto page = files.page(directory[at].surface_id, content, row, account);
            if (const auto* status = std::get_if<surface_patch_status>(&page))
                return unavailable(*status, {"index", content.pages.rows()[row].sha256}, nullptr);
            // The lease keeps every page that was read, so the rows stay where they are.
            const auto& index = **std::get_if<std::shared_ptr<const index_content>>(&page);
            for (std::size_t i = 0; i < index.entries.size(); ++i) {
                const auto& entry = index.entries.rows()[i];
                entries.emplace(entry.key.view(), pinned_entry{&entry, &index.patches[i]});
            }
        }
    }
    return std::nullopt;
}

std::optional<map_tile_failure> check_surfaces(const map_picture& picture, const pinned_entries& entries) {
    const fp::FpScope scope;
    auto at = entries.begin();
    for (const auto& surface : picture.surfaces) {
        const auto id = surface.ground.id;
        std::vector<patch_digest> patches;
        for (; at != entries.end() && at->first.surface_id == id; ++at)
            patches.push_back({at->first, foliage::parse_digest(at->second.entry->semantic_sha256)});
        const auto actual = surface_digest(*surface.row, patch_list_text(std::move(patches), scope), scope);
        const auto& named = surface.row->semantic_sha256;
        if (actual && named == actual)
            continue;
        refusal error(reason::digest_mismatch);
        error.digest_kind("surface semantics").subject_kind("surface").surface_id(id).entity_id(id);
        if (named)
            error.expected_hash(std::string_view(*named));
        if (actual)
            error.actual_hash(std::string_view(*actual));
        return map_tile_failure{std::move(error), {}};
    }
    return std::nullopt;
}

pinned_authored_identity_result pinned_identity(const generation_files& files, std::string_view closure,
                                                const authored_options& options) {
    pinned_entries entries;
    if (auto failure = read_entries(files, entries))
        return std::move(*failure);
    std::vector<authored_patch_fact> facts;
    facts.reserve(entries.size());
    for (const auto& [key, pinned] : entries) {
        const auto read = files.patch(*pinned.entry, *pinned.cell);
        if (const auto* failure = std::get_if<surface_storage_failure>(&read))
            return unavailable(failure->status, {"payload", pinned.entry->payload_sha256}, &pinned.entry->key,
                               failure->detail);
        facts.push_back({key, pinned.entry->semantic_sha256});
    }
    const auto& picture = files.lease().picture();
    if (auto failure = check_surfaces(picture, entries))
        return std::move(*failure);
    return hash_pinned_map_identity(*picture.root, picture.folder, facts, closure, options);
}

pinned_authored_identity_result whole_identity(map_lease lease, std::string_view closure,
                                               const authored_options& options) {
    const auto& picture = lease.picture();
    if (picture.form == root_form::document) {
        auto whole = hash_map_document_identity(*picture.root, closure, options);
        if (auto* refused = std::get_if<refusal>(&whole))
            return map_tile_failure{std::move(*refused), {}};
        if (const auto* missing = std::get_if<no_digest>(&whole))
            return *missing;
        return std::move(*std::get_if<std::string>(&whole));
    }
    if (auto invalid = validate_authored_identity(*picture.root, options))
        return map_tile_failure{std::move(*invalid), {}};
    auto files = generation_files::open(std::move(lease));
    if (auto* refused = std::get_if<refusal>(&files))
        return map_tile_failure{std::move(*refused), {}};
    return pinned_identity(*std::get_if<generation_files>(&files), closure, options);
}

} // namespace

pinned_authored_identity_result hash_generation_identity(map_lease lease, std::string_view closure,
                                                         const authored_options& options) noexcept {
    try {
        return whole_identity(std::move(lease), closure, options);
    } catch (...) {
        return map_tile_failure{refusal(reason::out_of_memory), {}};
    }
}

} // namespace khaoz::worlddata::map
