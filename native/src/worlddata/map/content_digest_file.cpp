#include "content_digest.hpp"

#include "map_root.hpp"
#include "map_tile_storage.hpp"
#include "surface_storage.hpp"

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

pinned_map_content_result pinned_content(const map_root& root, std::string_view directory) {
    constexpr std::int32_t scheme = 1;
    if (root.scheme_version() != scheme)
        return map_tile_failure{refusal(refusal_reason::document_hash_scheme_unsupported)
                                    .actual_version(root.scheme_version())
                                    .supported_versions({scheme})
                                    .field_path("schemeVersion")};

    map_content_digest digest;
    const map_tile_grid grid{root.tile_size(), root.sculpt_cell_size()};
    for (const auto& entry : root.tiles()) {
        const map_tile_coord coord{entry.x, entry.z};
        auto read = read_map_tile(directory, coord, entry.hash, grid, map_tile_read_mode::pinned);
        if (auto* error = std::get_if<map_tile_failure>(&read))
            return std::move(*error);
        const auto& tile = std::get<map_tile_content>(read);

        const auto path = map_tile_path({}, coord, entry.hash);
        if (const auto* error = std::get_if<refusal>(&path))
            return map_tile_failure{*error};
        const auto name = std::get<std::filesystem::path>(path).filename().string();
        auto valid = validate_map_tile(tile, grid, "pinned tile", name);
        if (auto* error = std::get_if<refusal>(&valid))
            return map_tile_failure{pinned_content_error(std::move(*error), entry)};
        auto& findings = std::get<map_tile_findings>(valid);
        if (!findings.empty()) {
            // MSVC may move the second argument before it reads the first, even in braces.
            auto first = pinned_content_error(findings.front(), entry);
            return map_tile_failure{std::move(first), std::move(findings)};
        }
        if (auto error = digest.add(tile.lists))
            return map_tile_failure{pinned_content_error(std::move(*error), entry)};
    }
    auto finished = digest.finish();
    if (auto* error = std::get_if<refusal>(&finished))
        return map_tile_failure{std::move(*error)};
    return std::move(std::get<std::string>(finished));
}

} // namespace

map_hash_result hash_map_document_content(const map_root& root) noexcept {
    const auto read = read_map_document_lists(root);
    if (const auto* error = std::get_if<refusal>(&read))
        return *error;
    map_content_digest digest;
    if (auto error = digest.add(std::get<map_tile_lists>(read)))
        return *error;
    return digest.finish();
}

pinned_map_content_result hash_pinned_map_content(const map_root& root, std::string_view directory) noexcept {
    try {
        return pinned_content(root, directory);
    } catch (const std::bad_alloc&) {
        return map_tile_failure{refusal(refusal_reason::out_of_memory)};
    } catch (const std::length_error&) {
        return map_tile_failure{refusal(refusal_reason::out_of_memory)};
    } catch (const std::filesystem::filesystem_error&) {
        return map_tile_failure{refusal(refusal_reason::document_tile_read_failed).source_name(directory)};
    }
}

} // namespace khaoz::worlddata::map
