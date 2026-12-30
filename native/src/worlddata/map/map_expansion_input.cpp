#include "map_expansion_input.hpp"

#include "foliage_json.hpp"
#include "generation_identity.hpp"

namespace khaoz::worlddata::map {
namespace {

void load_tiles(map_expansion_input& input, const generation_files& files) {
    const auto tiles = input.lease.picture().root->tiles();
    input.tiles.reserve(tiles.size());
    for (const auto& tile : tiles) {
        auto read = files.tile({tile.x, tile.z});
        if (const auto* failed = std::get_if<map_tile_failure>(&read))
            reject(failed->first);
        input.tiles.push_back(std::move(std::get<tile_cell::content>(read)));
    }
}

std::shared_ptr<const map_expansion_patches> load_patches(const generation_files& files) {
    pinned_entries entries;
    if (auto error = read_generation_entries(files, entries))
        reject(error->first);
    auto output = std::make_shared<map_expansion_patches>();
    output->payloads.reserve(entries.size());
    output->rows.reserve(entries.size());
    for (const auto& [key, row] : entries) {
        auto read = files.patch(*row.entry, *row.cell);
        if (const auto* failed = std::get_if<surface_storage_failure>(&read))
            reject(unavailable_generation_file(failed->status, surface_file_kind::patch, row.entry->payload_sha256,
                                               &row.entry->key, failed->detail)
                       .first);
        auto payload = std::move(std::get<patch_content_cell::content>(read));
        output->rows.push_back({payload.get(), foliage::parse_digest(row.entry->semantic_sha256)});
        output->payloads.push_back(std::move(payload));
    }
    return output;
}

} // namespace

std::shared_ptr<const map_expansion_input> load_expansion_input(map_lease lease, bool partial) {
    auto input = std::make_shared<map_expansion_input>(std::move(lease));
    const auto& picture = input->lease.picture();
    if (picture.form == root_form::document) {
        auto read = read_map_document_lists(*picture.root);
        if (const auto* failure = std::get_if<refusal>(&read))
            reject(*failure);
        input->whole.emplace(std::move(std::get<map_tile_lists>(read)));
    } else if (!partial) {
        auto opened = generation_files::open(map_lease::of(std::shared_ptr<const map_lease>(input, &input->lease)));
        if (const auto* failure = std::get_if<refusal>(&opened))
            reject(*failure);
        const auto& files = std::get<generation_files>(opened);
        load_tiles(*input, files);
        input->patches = load_patches(files);
    }
    return input;
}

} // namespace khaoz::worlddata::map
