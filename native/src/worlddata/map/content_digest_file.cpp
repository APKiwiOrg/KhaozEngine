#include "content_digest.hpp"

#include "map_root.hpp"
#include "map_tile_ceiling.hpp"
#include "surface_storage.hpp"

#include <cstddef>
#include <new>
#include <stdexcept>
#include <string>
#include <utility>
#include <variant>

namespace khaoz::worlddata::map {
namespace {

refusal pinned_content_error(refusal detail, const root_tile& tile) {
    if (detail.reason == refusal_reason::out_of_memory)
        return detail;
    return detail.tile_x(tile.x)
        .tile_z(tile.z)
        .expected_hash(std::string_view(tile.hash))
        .patch_status(static_cast<std::uint8_t>(surface_patch_status::corrupt));
}

std::optional<refusal> unknown_scheme(const map_root& root) {
    constexpr std::int32_t scheme = 1;
    if (root.scheme_version() == scheme)
        return std::nullopt;
    return refusal(refusal_reason::document_hash_scheme_unsupported)
        .actual_version(root.scheme_version())
        .supported_versions({scheme})
        .field_path("schemeVersion");
}

map_tile_storage_result pinned_tile(const map_root& root, std::string_view directory, const root_tile& entry,
                                    std::size_t byte_ceiling = max_map_tile_bytes) {
    if (auto refused = unknown_scheme(root))
        return map_tile_failure{std::move(*refused), {}};
    const map_tile_grid grid{root.tile_size(), root.sculpt_cell_size()};
    const map_tile_coord coord{entry.x, entry.z};
    auto read = read_map_tile(directory, coord, entry.hash, grid, map_tile_read_mode::pinned, byte_ceiling);
    const auto* tile = std::get_if<map_tile_content>(&read);
    if (tile == nullptr)
        return read;

    const auto path = map_tile_path({}, coord, entry.hash);
    const auto* location = std::get_if<std::filesystem::path>(&path);
    if (location == nullptr)
        return map_tile_failure{*std::get_if<refusal>(&path), {}};
    const auto name = location->filename().string();
    auto valid = validate_map_tile(*tile, grid, "pinned tile", name);
    auto* findings = std::get_if<map_tile_findings>(&valid);
    if (findings == nullptr)
        return map_tile_failure{pinned_content_error(std::move(*std::get_if<refusal>(&valid)), entry), {}};
    if (findings->empty())
        return read;
    // MSVC may move the second argument before it reads the first, even in braces.
    auto first = pinned_content_error(findings->front(), entry);
    return map_tile_failure{std::move(first), std::move(*findings)};
}

pinned_map_content_result pinned_content(const map_root& root, std::string_view directory) {
    if (auto refused = unknown_scheme(root))
        return map_tile_failure{std::move(*refused), {}};
    map_content_digest digest;
    for (const auto& entry : root.tiles()) {
        auto read = pinned_tile(root, directory, entry);
        const auto* tile = std::get_if<map_tile_content>(&read);
        if (tile == nullptr)
            return std::move(*std::get_if<map_tile_failure>(&read));
        if (auto error = digest.add(tile->lists))
            return map_tile_failure{pinned_content_error(std::move(*error), entry), {}};
    }
    auto finished = digest.finish();
    auto* text = std::get_if<std::string>(&finished);
    if (text == nullptr)
        return map_tile_failure{std::move(*std::get_if<refusal>(&finished)), {}};
    return std::move(*text);
}

template <typename Result, typename Read> Result guarded(std::string_view directory, Read read) noexcept {
    try {
        return read();
    } catch (const std::bad_alloc&) {
        return map_tile_failure{refusal(refusal_reason::out_of_memory), {}};
    } catch (const std::length_error&) {
        return map_tile_failure{refusal(refusal_reason::out_of_memory), {}};
    } catch (const std::filesystem::filesystem_error&) {
        return map_tile_failure{refusal(refusal_reason::document_tile_read_failed).source_name(directory), {}};
    }
}

} // namespace

map_hash_result hash_map_document_content(const map_root& root) noexcept {
    const auto read = read_map_document_lists(root);
    const auto* lists = std::get_if<map_tile_lists>(&read);
    if (lists == nullptr)
        return *std::get_if<refusal>(&read);
    map_content_digest digest;
    if (auto error = digest.add(*lists))
        return *error;
    return digest.finish();
}

pinned_map_content_result hash_pinned_map_content(const map_root& root, std::string_view directory) noexcept {
    return guarded<pinned_map_content_result>(directory, [&] { return pinned_content(root, directory); });
}

map_tile_storage_result read_pinned_tile(const map_root& root, std::string_view directory,
                                         const root_tile& entry) noexcept {
    return read_pinned_tile(root, directory, entry, max_map_tile_bytes);
}

map_tile_storage_result read_pinned_tile(const map_root& root, std::string_view directory, const root_tile& entry,
                                         std::size_t byte_ceiling) noexcept {
    return guarded<map_tile_storage_result>(directory,
                                            [&] { return pinned_tile(root, directory, entry, byte_ceiling); });
}

} // namespace khaoz::worlddata::map
